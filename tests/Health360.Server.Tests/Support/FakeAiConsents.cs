using System.Collections.Concurrent;
using Health360.Server.Ai;
using Health360.Server.Auth;

namespace Health360.Server.Tests.Support;

/// <summary>Answers consent questions without a database, and records who was asked about.</summary>
public sealed class FakeAiConsents : IAiConsents
{
    public bool PhotoAi { get; set; } = true;

    /// <summary>Answers given in order before <see cref="PhotoAi"/> is used.</summary>
    public ConcurrentQueue<bool> Next { get; } = new();

    public ConcurrentQueue<Guid> Asked { get; } = new();

    public Task<bool> HasPhotoAiAsync(SignedInUser user, CancellationToken cancellationToken)
    {
        Asked.Enqueue(user.UserId);
        return Task.FromResult(Next.TryDequeue(out var answer) ? answer : PhotoAi);
    }
}
