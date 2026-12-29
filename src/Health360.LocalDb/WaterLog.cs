using Health360.Domain.Units;
using PowerSync.Common.Client;
using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>One <c>water_entries</c> row: a drink of water as entered, and in ml.</summary>
public sealed class WaterEntryRow : IFromRow<WaterEntryRow>
{
    public string Id { get; set; } = "";

    public double Volume { get; set; }

    public string VolumeUnit { get; set; } = "";

    /// <summary>In ml; the server recomputes it as the app does, so a total never adds rounded values.</summary>
    public double VolumeMl { get; set; }

    public static WaterEntryRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        Volume = row.GetDoubleOrZero("Volume"),
        VolumeUnit = row.GetStringOr("VolumeUnit", ""),
        VolumeMl = row.GetDoubleOrZero("VolumeMl"),
    };
}

/// <summary>
/// Water drunk (<c>water_entries</c>, U) in the local database, apart from the food log: it has no nutrients to total,
/// and the water in foods and other drinks isn't counted. Writes are local first and upload when online.
/// </summary>
public static class WaterLog
{
    /// <summary>The units a volume may be entered in (the database's list).</summary>
    public static IReadOnlyList<string> Units { get; } = ["ml", "l", "fl_oz", "cup"];

    /// <summary>The most one entry holds, in ml: past any drink, so a volume typed in the wrong unit is caught.</summary>
    public const double MaxMl = 10000;

    private static readonly string DaySql =
        "SELECT id AS Id, volume AS Volume, volume_unit AS VolumeUnit, volume_ml AS VolumeMl FROM water_entries " +
        "WHERE profile_id = ? AND local_date = ? ORDER BY " + WorkoutLog.Instant("logged_at") + ", id";

    /// <summary>The profile's water for one day, in the order it was logged, now and after every change.</summary>
    public static IAsyncEnumerable<List<WaterEntryRow>> WatchDay(PowerSyncDatabase db, string profileId, DateOnly date, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Watch<WaterEntryRow>(DaySql, [profileId, FoodLog.Day(date)],
            new SQLWatchOptions { Signal = cancellationToken, TriggerImmediately = true });
    }

    public static Task<List<WaterEntryRow>> DayAsync(IPowerSyncDatabase db, string profileId, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.GetAll<WaterEntryRow>(DaySql, [profileId, FoodLog.Day(date)]);
    }

    /// <summary>Logs a volume of water on <paramref name="date"/> (this device's calendar) and returns the entry's id.</summary>
    /// <exception cref="ArgumentException">The volume isn't more than 0, is over <see cref="MaxMl"/>, or its unit isn't in <see cref="Units"/>.</exception>
    public static async Task<string> AddAsync(IPowerSyncDatabase db, string profileId, DateOnly date, double volume, string unit, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        if (!Units.Contains(unit) || UnitCodes.Convert(volume, unit, "ml") is not { } ml)
        {
            throw new ArgumentException("Choose ml, L, fl oz or cups.");
        }

        if (!double.IsFinite(ml) || ml <= 0)
        {
            throw new ArgumentException("Enter an amount more than 0.");
        }

        if (ml > MaxMl)
        {
            throw new ArgumentException("That is more than 10 L in one entry. Check the amount and its unit.");
        }

        var id = ExerciseLibrary.NewId(clock);
        var now = Timestamps.UtcNow(clock);
        await db.Execute(
            "INSERT INTO water_entries (id, profile_id, logged_at, local_date, volume, volume_unit, volume_ml, created_at, updated_at) " +
            "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
            [id, profileId, Timestamps.Utc(FoodLog.LoggedAtInstant(date, clock)), FoodLog.Day(date), volume, unit, ml, now, now]).ConfigureAwait(false);
        return id;
    }

    public static Task DeleteAsync(IPowerSyncDatabase db, string profileId, string id)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Execute("DELETE FROM water_entries WHERE id = ? AND profile_id = ?", [id, profileId]);
    }
}
