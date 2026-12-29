using Health360.Domain.Ids;
using PowerSync.Common.Client;
using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>One <c>water_targets</c> row: how much water a profile means to drink a day, as entered and in ml.</summary>
public sealed class WaterTargetRow : IFromRow<WaterTargetRow>
{
    public double Volume { get; set; }

    public string VolumeUnit { get; set; } = "";

    public double VolumeMl { get; set; }

    public static WaterTargetRow FromRow(IQueryRow row) => new()
    {
        Volume = row.GetDoubleOrZero("Volume"),
        VolumeUnit = row.GetStringOr("VolumeUnit", ""),
        VolumeMl = row.GetDoubleOrZero("VolumeMl"),
    };
}

/// <summary>
/// The profile's daily water target (<c>water_targets</c>, U) in the local database: at most one row per profile, and
/// none until the member sets one, since the app suggests no amount. It is apart from <c>nutrition_targets</c>, whose
/// row can't exist without energy and macronutrient settings. The row id is derived from the profile
/// (<see cref="IdFor"/>), so targets set offline on two devices end as one row: the last upload wins.
/// </summary>
public static class WaterTargetStore
{
    /// <summary>The largest target, in ml: past any daily intake, so a volume typed in the wrong unit is caught.</summary>
    public const double MaxMl = 20000;

    private const string MineSql =
        "SELECT volume AS Volume, volume_unit AS VolumeUnit, volume_ml AS VolumeMl FROM water_targets WHERE id = ? AND profile_id = ?";

    /// <summary>The row id for a profile; <c>private.water_target_id</c> on the server checks it.</summary>
    public static string IdFor(string profileId)
    {
        var profile = Guid.Parse(profileId).ToString("D");
        return UuidV8.FromName($"health360/water_targets/{profile}").ToString("D");
    }

    /// <summary>The profile's row (empty when no target is set), now and after every change.</summary>
    public static IAsyncEnumerable<List<WaterTargetRow>> Watch(PowerSyncDatabase db, string profileId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Watch<WaterTargetRow>(MineSql, [IdFor(profileId), profileId],
            new SQLWatchOptions { Signal = cancellationToken, TriggerImmediately = true });
    }

    public static async Task<WaterTargetRow?> GetAsync(IPowerSyncDatabase db, string profileId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.GetOptional<WaterTargetRow>(MineSql, [IdFor(profileId), profileId]).ConfigureAwait(false);
    }

    /// <summary>Sets the profile's daily target, replacing the one before.</summary>
    /// <exception cref="ArgumentException">The volume isn't more than 0, is over <see cref="MaxMl"/>, or its unit isn't in <see cref="WaterLog.Units"/>.</exception>
    public static async Task SaveAsync(IPowerSyncDatabase db, string profileId, double volume, string unit, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        var ml = WaterLog.ToMl(volume, unit, MaxMl, "That is more than 20 L a day. Check the amount and its unit.");
        var id = IdFor(profileId);
        var now = Timestamps.UtcNow(clock);
        await db.WriteTransaction(async tx =>
        {
            var created = await tx.GetOptional<NutritionTargetStore.Created>("SELECT created_at AS CreatedAt FROM water_targets WHERE id = ?", [id])
                .ConfigureAwait(false);
            // One PUT of the whole row, which uploads as an upsert, as NutritionTargetStore.SaveAsync explains: it also
            // holds when another device removed the target meanwhile.
            await tx.Execute(
                "INSERT OR REPLACE INTO water_targets (id, profile_id, volume, volume_unit, volume_ml, created_at, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                [id, profileId, volume, unit, ml, created?.CreatedAt ?? now, now]).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Removes the target, if one is set.</summary>
    public static Task DeleteAsync(IPowerSyncDatabase db, string profileId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Execute("DELETE FROM water_targets WHERE id = ? AND profile_id = ?", [IdFor(profileId), profileId]);
    }
}
