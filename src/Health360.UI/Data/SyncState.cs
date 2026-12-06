using Health360.LocalDb;
using Microsoft.Extensions.Logging;
using PowerSync.Common.Client;

namespace Health360.UI.Data;

/// <summary>
/// Whether this device is syncing, how many writes haven't reached the server (PLAN.md §2.7: the
/// "unsynced entries" indicator), and the writes the server rejected, with their retry and discard actions.
/// </summary>
public sealed partial class SyncState : IDisposable, IAsyncDisposable
{
    /// <summary>How often the upload queue is counted; PowerSync has no event for it.</summary>
    public static readonly TimeSpan PendingPollInterval = TimeSpan.FromSeconds(1);

    private readonly PowerSyncDatabase db;
    private readonly IRemoteWriter writer;
    private readonly TimeProvider clock;
    private readonly ILogger<SyncState> logger;
    private readonly PhotoUploader? photos;
    private readonly CancellationTokenSource stop = new();
    // The status watcher and the poll both refresh: one at a time, so the latest read is always the one applied. A read
    // from before an account clear can't land after one from after it (the clear raises a status event of its own).
    private readonly SemaphoreSlim refreshing = new(1, 1);
    private readonly CancellationToken stopping;
    private readonly Task workers;
    private int disposed;

    public SyncState(PowerSyncDatabase db, IRemoteWriter writer, TimeProvider clock, ILogger<SyncState> logger, PhotoUploader? photos = null)
    {
        this.db = db;
        this.writer = writer;
        this.clock = clock;
        this.logger = logger;
        this.photos = photos;
        stopping = stop.Token;
        Update(HasSynced);
        // Photo files upload in the background while the app runs, and again whenever the connection returns.
        photos?.Start();
        workers = Task.WhenAll(
            Task.Run(WatchStatusAsync, CancellationToken.None),
            Task.Run(PollPendingAsync, CancellationToken.None),
            Task.Run(WatchFailedAsync, CancellationToken.None));
    }

    /// <summary>Raised when anything here changes, possibly off the UI thread.</summary>
    public event Action? Changed;

    public bool Connected { get; private set; }

    /// <summary>
    /// True once this device has completed a sync as the signed-in user (so a missing profile row is really missing).
    /// Read from the database (<see cref="LocalDatabase.HasSyncedAsync"/>): PowerSync's own flag can carry over from
    /// the previous account.
    /// </summary>
    public bool HasSynced { get; private set; }

    /// <summary>Unsent writes, counting each progress photo whose files haven't uploaded yet as one.</summary>
    public long Pending { get; private set; }

    public IReadOnlyList<FailedUpload> Failed { get; private set; } = [];

    /// <summary>Sends a quarantined write again, after the user fixed what was wrong.</summary>
    public Task<RetryResult> RetryAsync(string id) => Uploads.RetryFailedUploadAsync(db, id, writer, clock);

    /// <summary>Drops a quarantined write for good.</summary>
    /// <remarks>
    /// A rejected progress-photo row is discarded as a photo (<see cref="PhotoUploader.DiscardFailedAsync"/>): its files
    /// in Storage and on the device go with it, so it doesn't linger looking uploaded. That needs a connection and
    /// throws <see cref="PhotoUploadException"/> without one.
    /// </remarks>
    public async Task DiscardAsync(string id)
    {
        var entry = Failed.FirstOrDefault(f => f.Id == id);
        // A rejected insert or update, whether or not PowerSync has rolled its row back yet; a rejected delete is just
        // dropped, like any other.
        if (photos is not null && entry is { TableName: "progress_photos", Op: not "DELETE" })
        {
            await photos.DiscardFailedAsync(entry.RowId).ConfigureAwait(false);
            return;
        }

        // A refused delete of a photo: the server kept the row, so its queued file deletes are dropped with it.
        if (photos is not null && entry is { TableName: "progress_photos", Op: "DELETE" })
        {
            await photos.DiscardRefusedDeleteAsync(id, entry.RowId).ConfigureAwait(false);
            return;
        }

        await Uploads.DiscardFailedUploadAsync(db, id).ConfigureAwait(false);
    }


    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        stop.Cancel();
        stop.Dispose();
    }

    /// <summary>Stops the background watchers and waits for them to finish.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        stop.Cancel();
        try
        {
            await workers.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Stopping; the watchers' own failures don't matter any more.
        }

        stop.Dispose();
        // Only once the watchers are done. Dispose doesn't wait for them, so it leaves this alone (a SemaphoreSlim that
        // was only awaited asynchronously holds nothing that needs disposing).
        refreshing.Dispose();
    }

    private async Task RefreshAsync()
    {
        await refreshing.WaitAsync(stopping).ConfigureAwait(false);
        try
        {
            bool hasSynced;
            try
            {
                hasSynced = await LocalDatabase.HasSyncedAsync(db).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Closing.
                return;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Checked again on the next tick (a clear or close can briefly interrupt it).
                LogFailed(logger, "checking for a completed sync", error.GetType().Name);
                hasSynced = HasSynced;
            }

            Update(hasSynced);
        }
        finally
        {
            refreshing.Release();
        }
    }

    private void Update(bool hasSynced)
    {
        var connected = db.CurrentStatus.Connected;
        if (connected == Connected && hasSynced == HasSynced)
        {
            return;
        }

        if (connected && !Connected)
        {
            photos?.Wake();
        }

        Connected = connected;
        HasSynced = hasSynced;
        Changed?.Invoke();
    }

    private async Task WatchStatusAsync()
    {
        try
        {
            await foreach (var _ in db.Events.OnStatusChanged.ListenAsync(stopping).ConfigureAwait(false))
            {
                await RefreshAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task PollPendingAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(PendingPollInterval, clock);
            do
            {
                // The status event isn't raised when only the first sync's completion is restored at launch.
                await RefreshAsync().ConfigureAwait(false);
                try
                {
                    var pending = await Uploads.PendingUploadCountAsync(db).ConfigureAwait(false)
                        + (photos is null ? 0 : await photos.PendingCountAsync().ConfigureAwait(false));
                    if (pending != Pending)
                    {
                        Pending = pending;
                        Changed?.Invoke();
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException and not ObjectDisposedException)
                {
                    // Counted again on the next tick (a clear or close can briefly interrupt it).
                    LogFailed(logger, "counting pending uploads", error.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false));
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task WatchFailedAsync()
    {
        try
        {
            await foreach (var rows in FailedUploads.Watch(db, stopping).ConfigureAwait(false))
            {
                Failed = rows;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is not ObjectDisposedException)
        {
            LogFailed(logger, "watching failed uploads", error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Sync state: {What} failed ({Error})")]
    private static partial void LogFailed(ILogger logger, string what, string error);
}
