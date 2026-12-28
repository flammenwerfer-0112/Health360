using System.Globalization;
using Health360.Domain.Nutrition;
using PowerSync.Common.Client;
using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>One <c>saved_meals</c> row (U, synced on the me stream).</summary>
public sealed class SavedMealRow : IFromRow<SavedMealRow>
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>How many items it was saved with; fewer on this device means the rest haven't synced yet.</summary>
    public long ItemCount { get; set; }

    public static SavedMealRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        Name = row.GetStringOr("Name", ""),
        ItemCount = row.GetLongOrZero("ItemCount"),
    };
}

/// <summary>One <c>saved_meal_items</c> row: the snapshot of one thing in a saved meal, as a log entry keeps it.</summary>
public sealed class SavedMealItemRow : IFromRow<SavedMealItemRow>
{
    public string Id { get; set; } = "";

    public string SavedMealId { get; set; } = "";

    public long Position { get; set; }

    public string Name { get; set; } = "";

    public string? Brand { get; set; }

    public double? Quantity { get; set; }

    public string? QuantityUnit { get; set; }

    public string? PortionName { get; set; }

    public double? Energy { get; set; }

    public double? Protein { get; set; }

    public double? Carbohydrate { get; set; }

    public double? Fat { get; set; }

    /// <summary>JSON text: other nutrients in the item's amount, by code.</summary>
    public string? Nutrients { get; set; }

    /// <summary>JSON text: codes whose amount is only a lower bound.</summary>
    public string? IncompleteNutrients { get; set; }

    public static SavedMealItemRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        SavedMealId = row.GetStringOr("SavedMealId", ""),
        Position = row.GetLongOrZero("Position"),
        Name = row.GetStringOr("Name", ""),
        Brand = row.GetStringOrNull("Brand"),
        Quantity = row.GetDoubleOrNull("Quantity"),
        QuantityUnit = row.GetStringOrNull("QuantityUnit"),
        PortionName = row.GetStringOrNull("PortionName"),
        Energy = row.GetDoubleOrNull("Energy"),
        Protein = row.GetDoubleOrNull("Protein"),
        Carbohydrate = row.GetDoubleOrNull("Carbohydrate"),
        Fat = row.GetDoubleOrNull("Fat"),
        Nutrients = row.GetStringOrNull("Nutrients"),
        IncompleteNutrients = row.GetStringOrNull("IncompleteNutrients"),
    };

    /// <summary>The item read as a log entry, so it is totalled exactly as the day is (<see cref="FoodLog.Total"/>).</summary>
    public FoodLogEntryRow AsEntry() => new()
    {
        Id = Id,
        Name = Name,
        Brand = Brand,
        Quantity = Quantity,
        QuantityUnit = QuantityUnit,
        PortionName = PortionName,
        Energy = Energy,
        Protein = Protein,
        Carbohydrate = Carbohydrate,
        Fat = Fat,
        Nutrients = Nutrients,
        IncompleteNutrients = IncompleteNutrients,
    };
}

/// <summary>A saved meal with its items in order.</summary>
public sealed record SavedMeal(SavedMealRow Meal, IReadOnlyList<SavedMealItemRow> Items)
{
    /// <summary>Whether every item it was saved with is on this device, so it can be logged and totalled here.</summary>
    public bool Complete => Items.Count > 0 && Items.Count == Meal.ItemCount;

    /// <summary>What logging it adds, totalled as a day is: a nutrient some items didn't list is a lower bound.</summary>
    public NutrientTotal Total() => FoodLog.Total([.. Items.Select(i => i.AsEntry())]);
}

/// <summary>
/// The profile's saved meals (<c>saved_meals</c> and <c>saved_meal_items</c>, U) in the local database. A saved meal
/// is made from entries already logged and keeps their snapshots, so it is logged offline, and a later change to a
/// food or recipe leaves it as it was saved. Logging one adds an entry per item (<c>entry_method</c>
/// <see cref="SavedMealEntry"/>), which the member can then delete one by one like any entry.
/// </summary>
public static class SavedMeals
{
    /// <summary>The <c>entry_method</c> of an entry logged from a saved meal.</summary>
    public const string SavedMealEntry = "saved_meal";

    /// <summary>The longest name, as the database allows.</summary>
    public const int MaxNameLength = 120;

    /// <summary>The most items one saved meal holds.</summary>
    public const int MaxItems = 50;

    private const string ItemColumns =
        "i.id AS Id, i.saved_meal_id AS SavedMealId, coalesce(i.position, 0) AS Position, i.name AS Name, i.brand AS Brand, " +
        "i.quantity AS Quantity, i.quantity_unit AS QuantityUnit, i.portion_name AS PortionName, i.energy AS Energy, i.protein AS Protein, " +
        "i.carbohydrate AS Carbohydrate, i.fat AS Fat, i.nutrients AS Nutrients, i.incomplete_nutrients AS IncompleteNutrients";

    /// <summary>
    /// The profile's saved meals whose name contains every word of <paramref name="query"/> (any, when it is empty), by
    /// name and at most <paramref name="limit"/> of them, with their items.
    /// </summary>
    public static async Task<IReadOnlyList<SavedMeal>> SearchAsync(IPowerSyncDatabase db, string profileId, string? query, int limit)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        var text = (query ?? "").Trim();
        if (text.Length > FoodLibrary.MaxQueryLength)
        {
            return [];
        }

        var sql = new System.Text.StringBuilder("SELECT id AS Id, name AS Name, coalesce(item_count, 0) AS ItemCount FROM saved_meals WHERE profile_id = ? ");
        var parameters = new List<object?> { profileId };
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            sql.Append("AND name LIKE ? ESCAPE '\\' ");
            parameters.Add("%" + EscapeLike(word) + "%");
        }

        sql.Append("ORDER BY name COLLATE NOCASE, id LIMIT ?");
        parameters.Add(limit);
        var meals = await db.GetAll<SavedMealRow>(sql.ToString(), [.. parameters]).ConfigureAwait(false);
        if (meals.Count == 0)
        {
            return [];
        }

        var items = await db.GetAll<SavedMealItemRow>(
            $"SELECT {ItemColumns} FROM saved_meal_items i WHERE i.profile_id = ? AND i.saved_meal_id IN ({string.Join(", ", meals.Select(_ => "?"))}) " +
            "ORDER BY i.position, i.id",
            [profileId, .. meals.Select(m => (object?)m.Id)]).ConfigureAwait(false);
        var byMeal = items.ToLookup(i => i.SavedMealId, StringComparer.Ordinal);
        return [.. meals.Select(m => new SavedMeal(m, [.. byMeal[m.Id]]))];
    }

    /// <summary>
    /// Saves the profile's entries <paramref name="entryIds"/>, in that order, as a meal named <paramref name="name"/>:
    /// each item copies its entry's name, amount and nutrient snapshot. Returns the saved meal's id.
    /// </summary>
    /// <exception cref="ArgumentException">The name is blank or too long, or there are no entries or too many.</exception>
    /// <exception cref="InvalidOperationException">An entry is no longer on this device.</exception>
    public static async Task<string> SaveAsync(IPowerSyncDatabase db, string profileId, string name, IReadOnlyList<string> entryIds, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(entryIds);
        ArgumentNullException.ThrowIfNull(clock);
        var label = CheckName(name);
        if (entryIds.Count == 0)
        {
            throw new ArgumentException("Log something in the meal before saving it.", nameof(entryIds));
        }

        if (entryIds.Count > MaxItems)
        {
            throw new ArgumentException($"A saved meal holds at most {MaxItems} items.", nameof(entryIds));
        }

        if (entryIds.Distinct(StringComparer.Ordinal).Count() != entryIds.Count)
        {
            throw new ArgumentException("Each entry can be saved once.", nameof(entryIds));
        }

        var id = ExerciseLibrary.NewId(clock);
        var now = Timestamps.UtcNow(clock);
        await db.WriteTransaction(async tx =>
        {
            var found = await tx.GetAll<WorkoutPlans.IdOnly>(
                $"SELECT id AS Id FROM food_log_entries WHERE profile_id = ? AND id IN ({string.Join(", ", entryIds.Select(_ => "?"))})",
                [profileId, .. entryIds.Select(e => (object?)e)]).ConfigureAwait(false);
            if (found.Count != entryIds.Count)
            {
                throw new InvalidOperationException("Some of these entries are no longer on this device.");
            }

            await tx.Execute("INSERT INTO saved_meals (id, profile_id, name, item_count, created_at, updated_at) VALUES (?, ?, ?, ?, ?, ?)",
                [id, profileId, label, entryIds.Count, now, now]).ConfigureAwait(false);
            for (var position = 0; position < entryIds.Count; position++)
            {
                await tx.Execute(
                    "INSERT INTO saved_meal_items (id, profile_id, saved_meal_id, position, food_id, recipe_id, name, brand, quantity, quantity_unit, " +
                    "portion_name, basis, base_amount, energy, protein, carbohydrate, fat, nutrients, incomplete_nutrients, is_estimate, created_at, updated_at) " +
                    "SELECT ?, profile_id, ?, ?, food_id, recipe_id, name, brand, quantity, quantity_unit, portion_name, basis, base_amount, " +
                    "energy, protein, carbohydrate, fat, coalesce(nutrients, '{}'), coalesce(incomplete_nutrients, '[]'), coalesce(is_estimate, 0), ?, ? " +
                    "FROM food_log_entries WHERE id = ? AND profile_id = ?",
                    [ExerciseLibrary.NewId(clock), id, position, now, now, entryIds[position], profileId]).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Logs every item of a saved meal in <paramref name="meal"/> on <paramref name="date"/>, in the saved order, as
    /// new entries with the items' snapshots. Returns the entries' ids.
    /// </summary>
    /// <exception cref="InvalidOperationException">The saved meal, or its items, aren't on this device.</exception>
    public static async Task<IReadOnlyList<string>> LogAsync(
        IPowerSyncDatabase db, string profileId, string savedMealId, string meal, DateOnly date, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        FoodLog.CheckMeal(meal);
        var ids = new List<string>();
        await db.WriteTransaction(async tx =>
        {
            var saved = await tx.GetOptional<SavedMealRow>(
                "SELECT id AS Id, name AS Name, coalesce(item_count, 0) AS ItemCount FROM saved_meals WHERE id = ? AND profile_id = ?",
                [savedMealId, profileId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That saved meal is no longer on this device.");
            var items = await tx.GetAll<WorkoutPlans.IdOnly>(
                "SELECT id AS Id FROM saved_meal_items WHERE saved_meal_id = ? AND profile_id = ? ORDER BY position, id",
                [savedMealId, profileId]).ConfigureAwait(false);
            if (items.Count == 0 || items.Count != saved.ItemCount)
            {
                throw new InvalidOperationException("Some of this saved meal's items haven't synced to this device yet.");
            }

            // A millisecond apart, so the day lists them in the saved order (it sorts by when an entry was logged), and
            // after everything already logged that day: on another day every logging starts at noon, so logging the same
            // meal twice there would otherwise interleave the two.
            var loggedAt = FoodLog.LoggedAtInstant(date, clock);
            var latest = await tx.GetOptional<LoggedAtOnly>(
                "SELECT logged_at AS LoggedAt FROM food_log_entries WHERE profile_id = ? AND local_date = ? " +
                $"ORDER BY {WorkoutLog.Instant("logged_at")} DESC LIMIT 1", [profileId, FoodLog.Day(date)]).ConfigureAwait(false);
            if (latest?.LoggedAt is { } text
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var last)
                && last >= loggedAt)
            {
                loggedAt = last.AddMilliseconds(1);
            }

            var now = Timestamps.UtcNow(clock);
            for (var i = 0; i < items.Count; i++)
            {
                var id = ExerciseLibrary.NewId(clock);
                await tx.Execute(
                    "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, food_id, recipe_id, name, brand, quantity, " +
                    "quantity_unit, portion_name, basis, base_amount, energy, protein, carbohydrate, fat, nutrients, incomplete_nutrients, is_estimate, " +
                    "created_at, updated_at) " +
                    "SELECT ?, profile_id, ?, ?, ?, ?, food_id, recipe_id, name, brand, quantity, quantity_unit, portion_name, basis, base_amount, " +
                    "energy, protein, carbohydrate, fat, coalesce(nutrients, '{}'), coalesce(incomplete_nutrients, '[]'), coalesce(is_estimate, 0), ?, ? " +
                    "FROM saved_meal_items WHERE id = ? AND profile_id = ?",
                    [id, Timestamps.Utc(loggedAt.AddMilliseconds(i)), FoodLog.Day(date), meal, SavedMealEntry, now, now, items[i].Id, profileId])
                    .ConfigureAwait(false);
                ids.Add(id);
            }
        }).ConfigureAwait(false);
        return ids;
    }

    /// <summary>
    /// Deletes a saved meal and its items. Entries already logged from it stay. The items are deleted here too, not
    /// left to the server's cascade, so they leave this device at once.
    /// </summary>
    public static Task DeleteAsync(IPowerSyncDatabase db, string profileId, string savedMealId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.WriteTransaction(async tx =>
        {
            await tx.Execute("DELETE FROM saved_meal_items WHERE saved_meal_id = ? AND profile_id = ?", [savedMealId, profileId]).ConfigureAwait(false);
            await tx.Execute("DELETE FROM saved_meals WHERE id = ? AND profile_id = ?", [savedMealId, profileId]).ConfigureAwait(false);
        });
    }

    private sealed class LoggedAtOnly : IFromRow<LoggedAtOnly>
    {
        public string? LoggedAt { get; set; }

        public static LoggedAtOnly FromRow(IQueryRow row) => new()
        {
            LoggedAt = row.GetStringOrNull("LoggedAt"),
        };
    }

    private static string CheckName(string? name)
    {
        var label = (name ?? "").Trim();
        if (label.Length == 0)
        {
            throw new ArgumentException("Give the meal a name.", nameof(name));
        }

        if (label.Length > MaxNameLength)
        {
            throw new ArgumentException($"Keep the name to {MaxNameLength} characters.", nameof(name));
        }

        return label;
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
