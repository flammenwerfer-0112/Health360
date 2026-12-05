using System.Net;
using System.Text;

namespace Health360.LocalDb.Tests.Support;

/// <summary><c>Health360.Server</c> in place of the network: answers in the order queued, and records each request.</summary>
public sealed class FakeApi : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> responses = new();

    public List<(string Line, string? Authorization)> Requests { get; } = [];

    /// <summary>Each request's body, or null for one without.</summary>
    public List<string?> Bodies { get; } = [];

    public void Reply(HttpStatusCode status, string body) =>
        responses.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    public void Fail() => responses.Enqueue(() => throw new HttpRequestException("connection refused"));

    // HttpClient's own timeout surfaces as a TaskCanceledException the caller didn't ask for.
    public void TimeOut() => responses.Enqueue(() => throw new TaskCanceledException("timed out"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(($"{request.Method} {request.RequestUri!.AbsolutePath}", request.Headers.Authorization?.ToString()));
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        return responses.Dequeue()();
    }
}
