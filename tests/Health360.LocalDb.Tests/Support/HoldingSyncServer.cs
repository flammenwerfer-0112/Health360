using System.Net;
using System.Net.Sockets;

namespace Health360.LocalDb.Tests.Support;

/// <summary>
/// A stand-in PowerSync endpoint that accepts every connection and never answers, so a sync client that dials it stays
/// connecting until it gives up. It counts the sync requests made and the ones the client still holds open: once sync
/// is stopped, the client has closed every one and sends no more. That is what "sync stopped" means on the wire, which
/// the SDK's status flags can lag behind.
/// <para>
/// A request is a connection the client has written to. A connection that never carries a request isn't one: .NET's
/// HttpClient finishes dialling a connection even when the request that asked for it is cancelled first, and parks it
/// idle in its pool (about 75 s: the 1 min <c>PooledConnectionIdleTimeout</c> plus the pool's cleanup interval). Such a
/// socket sends nothing, no credentials included, and nothing can use it once its sync stream is gone, so it isn't
/// sync. <see cref="Accepted"/> still counts it.
/// </para>
/// </summary>
public sealed class HoldingSyncServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task accepting;
    private readonly object gate = new();
    private int accepted;
    private int requests;
    private int openRequests;

    public HoldingSyncServer()
    {
        listener.Start();
        Url = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        accepting = Task.Run(AcceptAsync);
    }

    public Uri Url { get; }

    /// <summary>TCP connections the client has made so far, with or without a request on them.</summary>
    public int Accepted => Volatile.Read(ref accepted);

    /// <summary>Sync requests the client has sent so far.</summary>
    public int Requests
    {
        get
        {
            lock (gate)
            {
                return requests;
            }
        }
    }

    /// <summary>Sync requests whose connection the client still holds open.</summary>
    public int OpenRequests
    {
        get
        {
            lock (gate)
            {
                return openRequests;
            }
        }
    }

    /// <summary>Waits until the client has sent at least <paramref name="count"/> sync requests, or <paramref name="timeout"/> passes.</summary>
    public Task<bool> RequestsAtLeastAsync(int count, TimeSpan timeout, CancellationToken cancellationToken) =>
        WaitUntilAsync(() => Requests >= count, timeout, cancellationToken);

    /// <summary>Waits until the client has closed the connection of every sync request, or <paramref name="timeout"/> passes.</summary>
    public Task<bool> AllRequestsClosedAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        WaitUntilAsync(() => OpenRequests == 0, timeout, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        try
        {
            await accepting;
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        stop.Dispose();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, cancellationToken);
        }

        return condition();
    }

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(stop.Token);
            Interlocked.Increment(ref accepted);
            _ = HoldAsync(client);
        }
    }

    // Reads and ignores the request, never replying, until the client closes the connection.
    private async Task HoldAsync(TcpClient client)
    {
        var carriedRequest = false;
        using (client)
        {
            var buffer = new byte[4096];
            try
            {
                var stream = client.GetStream();
                while (await stream.ReadAsync(buffer, stop.Token) > 0)
                {
                    if (!carriedRequest)
                    {
                        carriedRequest = true;
                        lock (gate)
                        {
                            requests++;
                            openRequests++;
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        if (carriedRequest)
        {
            lock (gate)
            {
                openRequests--;
            }
        }
    }
}
