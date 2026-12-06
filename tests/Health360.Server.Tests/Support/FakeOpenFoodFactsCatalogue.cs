using System.Collections.Concurrent;
using Health360.Contracts.Nutrition;
using Health360.Server.Auth;
using Health360.Server.Foods;

namespace Health360.Server.Tests.Support;

/// <summary>An imported Open Food Facts catalogue without a database: empty unless products are added.</summary>
public sealed class FakeOpenFoodFactsCatalogue : IOpenFoodFactsCatalogue
{
    public ConcurrentDictionary<string, BarcodeMatch> Products { get; } = new();

    /// <summary>Thrown by every read when set, as a database that can't be reached would.</summary>
    public Exception? Throws { get; set; }

    public ConcurrentQueue<(Guid User, string Gtin)> Asked { get; } = new();

    public Task<BarcodeMatch?> FindAsync(SignedInUser user, string gtin14, CancellationToken cancellationToken)
    {
        Asked.Enqueue((user.UserId, gtin14));
        if (Throws is not null)
        {
            return Task.FromException<BarcodeMatch?>(Throws);
        }

        return Task.FromResult(Products.TryGetValue(gtin14, out var match) ? match : null);
    }
}
