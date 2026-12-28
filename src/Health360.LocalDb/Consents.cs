using PowerSync.Common.Client;
using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>One <c>consents</c> decision as the local database holds it.</summary>
public sealed class ConsentRow : IFromRow<ConsentRow>
{
    public string Id { get; set; } = "";

    public string Kind { get; set; } = "";

    public string Version { get; set; } = "";

    /// <summary>1 for a grant, 0 for a refusal or withdrawal.</summary>
    public long Granted { get; set; }

    public string DecidedAt { get; set; } = "";

    public static ConsentRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        Kind = row.GetStringOr("Kind", ""),
        Version = row.GetStringOr("Version", ""),
        Granted = row.GetLongOrZero("Granted"),
        DecidedAt = row.GetStringOr("DecidedAt", ""),
    };
}

/// <summary>
/// The user's consent decisions (<c>consents</c>, U), in the local database. The table is append-only, on the server
/// and here: each decision is a new row, never an edit, so a withdrawal can't be lost to a grant that synced later,
/// and the history of what was agreed to, and when, is kept. The latest decision for a kind is the one that counts.
/// </summary>
public static class Consents
{
    /// <summary>Lets the server send a photo to Claude (PLAN.md §2.5: no AI on photos without it).</summary>
    public const string PhotoAi = "photo_ai";

    // The server orders by decided_at, then created_at (its own clock), then id. A row written here has no created_at
    // until it syncs back, and decisions made here are never tied (RecordAsync), so the id only breaks ties between
    // devices. Times are compared as instants: synced ones arrive in Postgres' text form.
    private static readonly string LatestSql =
        "SELECT id AS Id, kind AS Kind, version AS Version, granted AS Granted, decided_at AS DecidedAt " +
        $"FROM consents WHERE profile_id = ? AND kind = ? ORDER BY {WorkoutLog.Instant("decided_at")} DESC, id DESC LIMIT 1";

    private static readonly string LastDecidedSql =
        $"SELECT max({WorkoutLog.Instant("decided_at")}) AS Day FROM consents WHERE profile_id = ? AND kind = ?";

    /// <summary>The profile's latest decision on <paramref name="kind"/>, or null when it has made none.</summary>
    public static async Task<ConsentRow?> LatestAsync(IPowerSyncDatabase db, string profileId, string kind)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        return await db.GetOptional<ConsentRow>(LatestSql, [profileId, kind]).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a decision: a new row, decided now by this device's clock. <c>created_at</c> is left for the server
    /// to set when the row arrives, since the server also orders by it, so a decision from a device with a wrong
    /// clock can't outrank a later one. A decision is always dated after the latest one this device has for the kind
    /// (by a millisecond, if the clock says otherwise), so one made right after another, or after the clock was set
    /// back, is the one that counts here and on the server. Returns the row id.
    /// </summary>
    public static async Task<string> RecordAsync(
        IPowerSyncDatabase db, string profileId, string kind, string version, bool granted, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentException.ThrowIfNullOrEmpty(version);
        ArgumentNullException.ThrowIfNull(clock);
        var id = ExerciseLibrary.NewId(clock);
        await db.WriteTransaction(async tx =>
        {
            // Stored to the millisecond, so compared at that precision: a decision later by less than that still moves on.
            var decided = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
            var last = await tx.GetOptional<LastDecided>(LastDecidedSql, [profileId, kind]).ConfigureAwait(false);
            if (last?.Day is { } day)
            {
                var lastInstant = DateTimeOffset.UnixEpoch.AddMilliseconds(Math.Round((day - UnixEpochJulianDay) * MillisecondsPerDay));
                if (decided <= lastInstant)
                {
                    decided = lastInstant.AddMilliseconds(1);
                }
            }

            await tx.Execute(
                "INSERT INTO consents (id, profile_id, kind, version, granted, decided_at) VALUES (?, ?, ?, ?, ?, ?)",
                [id, profileId, kind, version, granted ? 1 : 0, Timestamps.Utc(decided)]).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return id;
    }

    private const double UnixEpochJulianDay = 2440587.5;

    private const double MillisecondsPerDay = 86_400_000;

    private sealed class LastDecided : IFromRow<LastDecided>
    {
        public double? Day { get; set; }

        public static LastDecided FromRow(IQueryRow row) => new()
        {
            Day = row.GetDoubleOrNull("Day"),
        };
    }
}
