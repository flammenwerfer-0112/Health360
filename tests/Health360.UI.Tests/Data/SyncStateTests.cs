using Health360.LocalDb;
using Health360.UI.Data;
using Health360.UI.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using PowerSync.Common.Client;
using PowerSync.Common.DB.Crud;

namespace Health360.UI.Tests.Data;

public sealed class SyncStateTests : IAsyncLifetime
{
    private App app = null!;

    public async ValueTask InitializeAsync() => app = await App.StartAsync();

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task ListsTheQuarantineAsItChanges()
    {
        using var sync = new SyncState(app.Database.Db, new App.NoWriter(), TimeProvider.System, NullLogger<SyncState>.Instance);
        await Until(() => sync.Failed.Count == 0);

        await app.Database.Db.Execute(
            "INSERT INTO failed_uploads (id, table_name, row_id, op, data, error_code, error_message, failed_at) VALUES ('crud-7', 'measurements', 'n1', 'PUT', '{}', '23505', 'duplicate key', '2026-10-30T11:00:00.000Z')");
        await Until(() => sync.Failed.Count == 1);

        var failed = sync.Failed[0];
        Assert.Equal(("crud-7", "measurements", "PUT", "23505", "duplicate key"), (failed.Id, failed.TableName, failed.Op, failed.ErrorCode, failed.ErrorMessage));

        await sync.DiscardAsync("crud-7");
        await Until(() => sync.Failed.Count == 0);
    }

    [Fact]
    public async Task CountsWritesWaitingToUpload()
    {
        using var sync = new SyncState(app.Database.Db, new App.NoWriter(), TimeProvider.System, NullLogger<SyncState>.Instance);

        await app.Database.Db.Execute("INSERT INTO measurements (id, profile_id, method) VALUES ('n1', 'p', 'offline')");

        await Until(() => sync.Pending == 1);
        Assert.False(sync.Connected);
    }

    // After an account switch, PowerSync.Common 1.0.0 could still apply the previous user's last status event once the
    // database is cleared, and its HasSynced then stayed true. The badge must not say "all synced" for the new user.
    [Fact]
    public async Task APreviousUsersSyncStatusLeftOverAfterAClearDoesNotCountAsSynced()
    {
        var directory = Path.Combine(Path.GetTempPath(), "health360-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var db = new LeftoverStatusDatabase(new PowerSyncDatabaseOptions
        {
            Database = new SQLOpenOptions { DbFilename = Path.Combine(directory, "test.db") },
            Schema = AppSchema.Schema,
        });
        try
        {
            await db.Init();
            await using var sync = new SyncState(db, new App.NoWriter(), TimeProvider.System, NullLogger<SyncState>.Instance);

            db.ApplyLeftover(new SyncStatus(new SyncStatusOptions { HasSynced = true, LastSyncedAt = DateTime.UtcNow.AddMinutes(-1) }));
            await Until(() => db.CurrentStatus.HasSynced == true);
            await Task.Delay(SyncState.PendingPollInterval * 2, TestContext.Current.CancellationToken);
            Assert.False(sync.HasSynced);

            // A sync this database completed itself does count.
            await db.Execute("INSERT INTO ps_sync_state (priority, last_synced_at) VALUES (2147483647, unixepoch() * 1000000)");
            await Until(() => sync.HasSynced);
        }
        finally
        {
            await db.Close();
            Directory.Delete(directory, recursive: true);
        }
    }

    // A refresh whose read finished before an account clear can still be applied after it; the clear's own status
    // event then queues a refresh that reads the cleared database. Polling is frozen here, so only that event can
    // correct the badge.
    [Fact]
    public async Task AnAccountClearResetsHasSyncedThroughItsOwnStatusEvent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "health360-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var db = new LeftoverStatusDatabase(new PowerSyncDatabaseOptions
        {
            Database = new SQLOpenOptions { DbFilename = Path.Combine(directory, "test.db") },
            Schema = AppSchema.Schema,
        });
        try
        {
            await db.Init();
            await using var sync = new SyncState(db, new App.NoWriter(), new FrozenClock(), NullLogger<SyncState>.Instance);

            await db.Execute("INSERT INTO ps_sync_state (priority, last_synced_at) VALUES (2147483647, unixepoch() * 1000000)");
            db.ApplyLeftover(new SyncStatus(new SyncStatusOptions { HasSynced = true, LastSyncedAt = DateTime.UtcNow }));
            await Until(() => sync.HasSynced);

            await db.DisconnectAndClear();
            await Until(() => !sync.HasSynced);
        }
        finally
        {
            await db.Close();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RetryWithoutAConnectionKeepsTheEntry()
    {
        using var sync = new SyncState(app.Database.Db, new App.NoWriter(), TimeProvider.System, NullLogger<SyncState>.Instance);
        await app.Database.Db.Execute(
            "INSERT INTO failed_uploads (id, table_name, row_id, op, data, error_code, error_message, failed_at) VALUES ('crud-7', 'measurements', 'n1', 'PUT', '{}', '23505', 'duplicate key', '2026-10-30T11:00:00.000Z')");

        Assert.Equal(RetryResult.Offline, await sync.RetryAsync("crud-7"));
        Assert.Equal(1, await Uploads.FailedUploadCountAsync(app.Database.Db));
    }

    /// <summary>A clock whose timers never fire, so the pending-count poll runs only once, at start.</summary>
    private sealed class FrozenClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NeverTimer();

        private sealed class NeverTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Applies a status event as PowerSync's own listener does, standing in for one the SDK applies late.</summary>
    private sealed class LeftoverStatusDatabase(PowerSyncDatabaseOptions options) : PowerSyncDatabase(options)
    {
        public void ApplyLeftover(SyncStatus status)
        {
            CurrentStatus = status;
            Events.Emit(new PowerSyncDBEvents.StatusChangedEvent(status));
        }
    }
}
