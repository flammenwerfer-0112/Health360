using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.Domain.Units;
using PowerSync.Common.Client;
using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>A food as it can be logged: its basis, values per 100 of it, and named portions.</summary>
public sealed record LoggableFood(
    string Id, string Name, string? Brand, string Source, FoodBasis Basis, NutrientAmounts Per100, IReadOnlyList<FoodPortion> Portions);

/// <summary>One <c>foods</c> row (a household's food, synced on the household stream).</summary>
public sealed class FoodRow : IFromRow<FoodRow>
{
    public string Id { get; set; } = "";

    public string? HouseholdId { get; set; }

    public string Source { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Brand { get; set; }

    /// <summary>The package's barcode as entered (8 to 14 digits), or null.</summary>
    public string? Barcode { get; set; }

    public string Basis { get; set; } = "";

    public double? Energy100 { get; set; }

    public double? Protein100 { get; set; }

    public double? Carbohydrate100 { get; set; }

    public double? Fat100 { get; set; }

    /// <summary>JSON text: other nutrients per 100 by code.</summary>
    public string? Nutrients100 { get; set; }

    /// <summary>JSON text: <c>[{"name", "amount"}]</c>.</summary>
    public string? Portions { get; set; }

    public static FoodRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        HouseholdId = row.GetStringOrNull("HouseholdId"),
        Source = row.GetStringOr("Source", ""),
        Name = row.GetStringOr("Name", ""),
        Brand = row.GetStringOrNull("Brand"),
        Barcode = row.GetStringOrNull("Barcode"),
        Basis = row.GetStringOr("Basis", ""),
        Energy100 = row.GetDoubleOrNull("Energy100"),
        Protein100 = row.GetDoubleOrNull("Protein100"),
        Carbohydrate100 = row.GetDoubleOrNull("Carbohydrate100"),
        Fat100 = row.GetDoubleOrNull("Fat100"),
        Nutrients100 = row.GetStringOrNull("Nutrients100"),
        Portions = row.GetStringOrNull("Portions"),
    };

    /// <summary>
    /// The food as the log uses it, or null when a synced row can't be read (an unknown basis), so one bad row can't
    /// break the screen. A malformed nutrient map or portion list reads as empty: those values are then unknown.
    /// </summary>
    public LoggableFood? ToFood()
    {
        if (!FoodBases.TryParse(Basis, out var basis))
        {
            return null;
        }

        var amounts = new List<KeyValuePair<string, double>>();
        AddMacro(amounts, Nutrient.Energy, Energy100);
        AddMacro(amounts, Nutrient.Protein, Protein100);
        AddMacro(amounts, Nutrient.Carbohydrate, Carbohydrate100);
        AddMacro(amounts, Nutrient.Fat, Fat100);
        amounts.AddRange(FoodJson.NutrientMap(Nutrients100).Where(kv => !IsMacro(kv.Key)));
        return new LoggableFood(Id, Name, Brand, Source, basis, NutrientAmounts.Create(amounts), FoodJson.Portions(Portions));
    }

    private static void AddMacro(List<KeyValuePair<string, double>> amounts, Nutrient nutrient, double? value)
    {
        if (value is { } v && double.IsFinite(v) && v >= 0)
        {
            amounts.Add(KeyValuePair.Create(nutrient.Code, v));
        }
    }

    internal static bool IsMacro(string code) => Nutrient.Macros.Any(m => m.Code == code);
}

/// <summary>One <c>food_log_entries</c> row as the Food tab shows it.</summary>
public sealed class FoodLogEntryRow : IFromRow<FoodLogEntryRow>
{
    public string Id { get; set; } = "";

    public string LoggedAt { get; set; } = "";

    public string LocalDate { get; set; } = "";

    public string Meal { get; set; } = "";

    public string EntryMethod { get; set; } = "";

    public string? FoodId { get; set; }

    public string Name { get; set; } = "";

    public string? Brand { get; set; }

    public double? Quantity { get; set; }

    public string? QuantityUnit { get; set; }

    public string? PortionName { get; set; }

    /// <summary>What <see cref="BaseAmount"/> is in, "g" or "ml"; null for a quick add or a recipe's servings.</summary>
    public string? Basis { get; set; }

    /// <summary>The amount in g or ml of <see cref="Basis"/>.</summary>
    public double? BaseAmount { get; set; }

    public double? Energy { get; set; }

    public double? Protein { get; set; }

    public double? Carbohydrate { get; set; }

    public double? Fat { get; set; }

    /// <summary>JSON text: other nutrients in the amount eaten, by code.</summary>
    public string? Nutrients { get; set; }

    /// <summary>JSON text: codes whose amount is only a lower bound.</summary>
    public string? IncompleteNutrients { get; set; }

    public long IsEstimate { get; set; }

    public static FoodLogEntryRow FromRow(IQueryRow row) => new()
    {
        Id = row.GetStringOr("Id", ""),
        LoggedAt = row.GetStringOr("LoggedAt", ""),
        LocalDate = row.GetStringOr("LocalDate", ""),
        Meal = row.GetStringOr("Meal", ""),
        EntryMethod = row.GetStringOr("EntryMethod", ""),
        FoodId = row.GetStringOrNull("FoodId"),
        Name = row.GetStringOr("Name", ""),
        Brand = row.GetStringOrNull("Brand"),
        Quantity = row.GetDoubleOrNull("Quantity"),
        QuantityUnit = row.GetStringOrNull("QuantityUnit"),
        PortionName = row.GetStringOrNull("PortionName"),
        Basis = row.GetStringOrNull("Basis"),
        BaseAmount = row.GetDoubleOrNull("BaseAmount"),
        Energy = row.GetDoubleOrNull("Energy"),
        Protein = row.GetDoubleOrNull("Protein"),
        Carbohydrate = row.GetDoubleOrNull("Carbohydrate"),
        Fat = row.GetDoubleOrNull("Fat"),
        Nutrients = row.GetStringOrNull("Nutrients"),
        IncompleteNutrients = row.GetStringOrNull("IncompleteNutrients"),
        IsEstimate = row.GetLongOrZero("IsEstimate"),
    };

    /// <summary>Everything the entry records, macronutrients included; unknown nutrients are absent.</summary>
    public NutrientAmounts Amounts()
    {
        var amounts = new List<KeyValuePair<string, double>>();
        void Add(Nutrient nutrient, double? value)
        {
            if (value is { } v && double.IsFinite(v) && v >= 0)
            {
                amounts.Add(KeyValuePair.Create(nutrient.Code, v));
            }
        }

        Add(Nutrient.Energy, Energy);
        Add(Nutrient.Protein, Protein);
        Add(Nutrient.Carbohydrate, Carbohydrate);
        Add(Nutrient.Fat, Fat);
        amounts.AddRange(FoodJson.NutrientMap(Nutrients).Where(kv => !FoodRow.IsMacro(kv.Key)));
        return NutrientAmounts.Create(amounts);
    }

    /// <summary>The codes the entry itself marks as lower bounds (a recipe with ingredients that didn't list them).</summary>
    public IReadOnlyList<string> Incomplete() => FoodJson.Codes(IncompleteNutrients);
}

/// <summary>An amount as entered: in <paramref name="Unit"/>, or a number of the portion <paramref name="PortionName"/> when it is null.</summary>
public sealed record FoodLogAmount(double Quantity, string? Unit, string? PortionName);

/// <summary>A quick add's name and values; null is unknown, not 0.</summary>
public sealed record QuickAddValues(string? Name, double? Energy, double? Protein, double? Carbohydrate, double? Fat);

/// <summary>
/// An edit of a log entry. <paramref name="Amount"/> and <paramref name="Values"/> are null when they weren't changed.
/// </summary>
public sealed record FoodLogEdit(string Meal, DateOnly Date, FoodLogAmount? Amount = null, QuickAddValues? Values = null);

/// <summary>
/// The household's own foods (<c>foods</c>, H) in the local database: entered by a member, or copies of catalogue
/// foods. Catalogue foods aren't synced; they are searched online through the API (not built yet).
/// </summary>
public static class FoodLibrary
{
    internal const string Columns =
        "f.id AS Id, f.household_id AS HouseholdId, f.source AS Source, f.name AS Name, f.brand AS Brand, f.barcode AS Barcode, f.basis AS Basis, " +
        "f.energy_100 AS Energy100, f.protein_100 AS Protein100, f.carbohydrate_100 AS Carbohydrate100, f.fat_100 AS Fat100, " +
        "f.nutrients_100 AS Nutrients100, f.portions AS Portions";

    /// <summary>
    /// The household foods whose name or brand contains <paramref name="query"/>, by name; all of them when it is empty.
    /// With <paramref name="householdId"/>, only that household's, filtered before the limit.
    /// </summary>
    public static Task<List<FoodRow>> SearchAsync(IPowerSyncDatabase db, string? query, int limit, string? householdId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        // Every word must appear in the name or the brand, as the catalogue search matches (search_catalogue_foods),
        // so a household copy is found by any query that found its catalogue food.
        var text = (query ?? "").Trim();
        if (text.Length > MaxQueryLength)
        {
            // Longer than any food name, so nothing can match every word; refused rather than searched by a prefix.
            return Task.FromResult(new List<FoodRow>());
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sql = new System.Text.StringBuilder(
            $"SELECT {Columns} FROM foods f WHERE f.household_id IS NOT NULL AND (? IS NULL OR f.household_id = ?) ");
        var parameters = new List<object?> { householdId, householdId };
        foreach (var word in words)
        {
            sql.Append("AND (f.name LIKE ? ESCAPE '\\' OR coalesce(f.brand, '') LIKE ? ESCAPE '\\') ");
            var pattern = "%" + EscapeLike(word) + "%";
            parameters.Add(pattern);
            parameters.Add(pattern);
        }

        sql.Append("ORDER BY f.name COLLATE NOCASE, f.id LIMIT ?");
        parameters.Add(limit);
        return db.GetAll<FoodRow>(sql.ToString(), [.. parameters]);
    }

    /// <summary>
    /// The household foods whose barcode is <paramref name="code"/> (the first step of barcode lookup,
    /// <see cref="BarcodeLookup"/>), by name; none when the code doesn't read as a GTIN. Codes are compared in their
    /// 14-digit form (<see cref="Gtin.Normalize"/>), so a UPC-A on the package finds the food saved under its EAN-13
    /// and the other way round. With <paramref name="householdId"/>, only that household's.
    /// </summary>
    public static Task<List<FoodRow>> FindByBarcodeAsync(IPowerSyncDatabase db, string? code, int limit, string? householdId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (Gtin.Normalize(code) is not { } gtin)
        {
            return Task.FromResult(new List<FoodRow>());
        }

        // A stored barcode is 8 to 14 digits (the foods check); zero-padded on the left it is the 14-digit form.
        return db.GetAll<FoodRow>(
            $"SELECT {Columns} FROM foods f WHERE f.household_id IS NOT NULL AND (? IS NULL OR f.household_id = ?) " +
            "AND f.barcode IS NOT NULL AND substr('00000000000000' || f.barcode, -14) = ? ORDER BY f.name COLLATE NOCASE, f.id LIMIT ?",
            [householdId, householdId, gtin, limit]);
    }

    /// <summary>The longest query searched: a food's name is at most 200 characters. Every word of it is matched.</summary>
    public const int MaxQueryLength = 200;

    /// <summary>
    /// The foods this profile logged most recently that are still on this device, newest first, leaving out its
    /// favorites, which are listed on their own (<see cref="FoodFavorites"/>).
    /// </summary>
    public static Task<List<FoodRow>> RecentAsync(IPowerSyncDatabase db, string profileId, int limit)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.GetAll<FoodRow>(
            $"SELECT {Columns} FROM foods f JOIN (SELECT food_id, max({WorkoutLog.Instant("logged_at")}) AS last FROM food_log_entries " +
            "WHERE profile_id = ? AND food_id IS NOT NULL GROUP BY food_id) r ON r.food_id = f.id " +
            "WHERE f.household_id IS NOT NULL " +
            "AND f.id NOT IN (SELECT food_id FROM food_favorites WHERE profile_id = ? AND food_id IS NOT NULL) ORDER BY r.last DESC, f.id LIMIT ?",
            [profileId, profileId, limit]);
    }

    /// <summary>
    /// Fires now and after every change to what the Food tab offers: the profile's households, saved meals and favorites, the household foods and recipes,
    /// whether written here or synced from another device. The caller reloads its choices.
    /// </summary>
    public static IAsyncEnumerable<List<WorkoutLog.ChangeStamp>> WatchChoices(PowerSyncDatabase db, string profileId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Watch<WorkoutLog.ChangeStamp>(
            "SELECT (SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM household_members WHERE profile_id = ?) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM households) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM foods WHERE household_id IS NOT NULL) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM recipes) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM recipe_ingredients) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM saved_meals WHERE profile_id = ?) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') || ';' FROM saved_meal_items WHERE profile_id = ?) || " +
            "(SELECT count(*) || ':' || coalesce(max(updated_at), '') FROM food_favorites WHERE profile_id = ?) AS Stamp",
            [profileId, profileId, profileId, profileId], new SQLWatchOptions { Signal = cancellationToken, TriggerImmediately = true });
    }

    public static Task<FoodRow?> GetAsync(IPowerSyncDatabase db, string id)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.GetOptional<FoodRow>($"SELECT {Columns} FROM foods f WHERE f.id = ? AND f.household_id IS NOT NULL", [id]);
    }

    /// <summary>
    /// Adds a food to the household, stored per 100 of its basis; it uploads when online and syncs to the other
    /// members.
    /// </summary>
    public static async Task<string> AddAsync(IPowerSyncDatabase db, string householdId, FoodInput input, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(householdId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(clock);
        new FoodInputValidator().ValidateAndThrow(input);
        var per100 = input.Per100();
        var id = ExerciseLibrary.NewId(clock);
        var now = Timestamps.UtcNow(clock);
        await db.WriteTransaction(async tx =>
        {
            _ = await tx.GetOptional<WorkoutPlans.IdOnly>("SELECT id AS Id FROM households WHERE id = ?", [householdId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That household is no longer on this device.");
            await tx.Execute(
                "INSERT INTO foods (id, household_id, source, name, brand, barcode, basis, energy_100, protein_100, carbohydrate_100, fat_100, " +
                "nutrients_100, portions, verified, created_at, updated_at) VALUES (?, ?, 'custom', ?, ?, ?, ?, ?, ?, ?, ?, '{}', ?, 0, ?, ?)",
                [id, householdId, input.Name.Trim(), string.IsNullOrWhiteSpace(input.Brand) ? null : input.Brand.Trim(), input.Barcode?.Trim(),
                    FoodBases.Code(input.Basis), per100[Nutrient.Energy], per100[Nutrient.Protein], per100[Nutrient.Carbohydrate],
                    per100[Nutrient.Fat], input.PortionsJson(), now, now]).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Saves an edited food. <paramref name="shown"/> is the food as the editor was opened with, and
    /// <paramref name="input"/> its values per 100 (<see cref="FoodInput.ValuesPer"/> 100). Only what differs between
    /// the two is written, so a change another member made to something else meanwhile stays. The basis is fixed: recipe
    /// ingredients store their amounts in it. Log entries and saved meals keep their own snapshots; recipes, which hold
    /// amounts of the food, are totalled with its new values.
    /// </summary>
    /// <exception cref="ValidationException">The table would refuse the values.</exception>
    /// <exception cref="InvalidOperationException">The food is no longer on this device.</exception>
    public static async Task UpdateAsync(IPowerSyncDatabase db, FoodRow shown, FoodInput input, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(clock);
        var before = shown.ToFood() ?? throw new InvalidOperationException("That food can't be read on this device.");
        if (input.Basis != before.Basis || input.ValuesPer != 100)
        {
            throw new ArgumentException("A food keeps its basis, and is edited per 100 of it.", nameof(input));
        }

        var barcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim();
        // A stored code that isn't a valid GTIN (from a synced row) doesn't stop the rest from being edited.
        new FoodInputValidator().ValidateAndThrow(barcode == shown.Barcode ? input with { Barcode = null } : input with { Barcode = barcode });

        var changes = new List<(string Column, object? Value)>();
        void Set(string column, object? value, object? was)
        {
            if (!Equals(value, was))
            {
                changes.Add((column, value));
            }
        }

        // The nutrients first, and as given: a value × 100 / 100 isn't always the same double.
        Set("energy_100", input.Energy, shown.Energy100);
        Set("protein_100", input.Protein, shown.Protein100);
        Set("carbohydrate_100", input.Carbohydrate, shown.Carbohydrate100);
        Set("fat_100", input.Fat, shown.Fat100);
        if (changes.Count > 0)
        {
            // No longer the values that were checked against the label or the source.
            changes.Add(("verified", 0));
        }

        Set("name", input.Name.Trim(), shown.Name);
        Set("brand", string.IsNullOrWhiteSpace(input.Brand) ? null : input.Brand.Trim(), shown.Brand);
        Set("barcode", barcode, shown.Barcode);
        if (!input.Portions.Select(p => new FoodPortion(p.Name.Trim(), p.Amount)).SequenceEqual(before.Portions))
        {
            changes.Add(("portions", input.PortionsJson()));
        }

        await db.WriteTransaction(async tx =>
        {
            _ = await tx.GetOptional<WorkoutPlans.IdOnly>("SELECT id AS Id FROM foods WHERE id = ? AND household_id IS NOT NULL", [shown.Id]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That food is no longer on this device.");
            if (changes.Count == 0)
            {
                return;
            }

            await tx.Execute(
                $"UPDATE foods SET {string.Join(", ", changes.Select(c => c.Column + " = ?"))}, updated_at = ? WHERE id = ?",
                [.. changes.Select(c => c.Value), Timestamps.UtcNow(clock), shown.Id]).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a household food. Entries and saved meals made from it keep their own snapshots. A food a recipe uses is
    /// refused, naming the recipes: the server refuses it too (the ingredient's foreign key), which covers a recipe
    /// that hasn't synced to this device; that delete is quarantined and sync brings the food back.
    /// </summary>
    /// <exception cref="InvalidOperationException">A recipe uses the food.</exception>
    public static Task DeleteAsync(IPowerSyncDatabase db, string id)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.WriteTransaction(async tx =>
        {
            var uses = await tx.GetAll<RecipeUse>(
                "SELECT DISTINCT i.recipe_id AS Id, r.name AS Name FROM recipe_ingredients i LEFT JOIN recipes r ON r.id = i.recipe_id " +
                "WHERE i.food_id = ? ORDER BY r.name COLLATE NOCASE, i.recipe_id", [id]).ConfigureAwait(false);
            if (uses.Count > 0)
            {
                var names = uses.Select(u => u.Name).OfType<string>().ToList();
                throw new InvalidOperationException(names.Count == 0
                    ? "A recipe uses this food, so it can't be deleted."
                    : $"This food is used in {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3} more" : "")}. " +
                        "Take it out of the recipe before deleting it.");
            }

            await tx.Execute("DELETE FROM foods WHERE id = ? AND household_id IS NOT NULL", [id]).ConfigureAwait(false);
        });
    }

    private sealed class RecipeUse : IFromRow<RecipeUse>
    {
        public string? Name { get; set; }

        public static RecipeUse FromRow(IQueryRow row) => new() { Name = row.GetStringOrNull("Name") };
    }

    /// <summary>
    /// Copies a catalogue food (from <see cref="ICatalogueSearch"/>) into the household so it can be logged and used in
    /// recipes offline, and returns the copy's id. The id is <see cref="FoodCopy.IdFor"/>, the same on every device, so
    /// a food already copied (here, or by another member and synced) is reused, unchanged, instead of copied again.
    /// The local row holds the values the search returned; on upload the server fills the copy from the catalogue row
    /// (<c>private.foods_copy</c>), and leaves an existing copy as it is.
    /// </summary>
    public static async Task<string> CopyFromCatalogueAsync(IPowerSyncDatabase db, string householdId, FoodRow catalogueFood, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(householdId);
        ArgumentNullException.ThrowIfNull(catalogueFood);
        ArgumentNullException.ThrowIfNull(clock);
        if (catalogueFood.HouseholdId is not null || !Guid.TryParse(catalogueFood.Id, out var foodId))
        {
            throw new ArgumentException("Only a catalogue food can be copied into a household.", nameof(catalogueFood));
        }

        if (catalogueFood.Source is not ("usda_fdc" or "open_food_facts") || catalogueFood.ToFood() is null)
        {
            throw new ArgumentException("That catalogue food can't be used on this device.", nameof(catalogueFood));
        }

        var household = Guid.Parse(householdId);
        var id = FoodCopy.IdFor(household, foodId).ToString("D");
        var now = Timestamps.UtcNow(clock);
        await db.WriteTransaction(async tx =>
        {
            _ = await tx.GetOptional<WorkoutPlans.IdOnly>("SELECT id AS Id FROM households WHERE id = ?", [householdId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That household is no longer on this device.");
            if (await tx.GetOptional<WorkoutPlans.IdOnly>("SELECT id AS Id FROM foods WHERE id = ?", [id]).ConfigureAwait(false) is not null)
            {
                return;
            }

            await tx.Execute(
                "INSERT INTO foods (id, household_id, source, name, brand, basis, energy_100, protein_100, carbohydrate_100, fat_100, " +
                "nutrients_100, portions, verified, copied_from, created_at, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?, ?, ?)",
                [id, household.ToString("D"), catalogueFood.Source, catalogueFood.Name, catalogueFood.Brand, catalogueFood.Basis,
                    catalogueFood.Energy100, catalogueFood.Protein100, catalogueFood.Carbohydrate100, catalogueFood.Fat100,
                    catalogueFood.Nutrients100 ?? "{}", catalogueFood.Portions ?? "[]", foodId.ToString("D"), now, now]).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return id;
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}

/// <summary>
/// The food log (<c>food_log_entries</c>, U) in the local database. Each entry keeps a snapshot of its name and the
/// nutrients in the amount eaten, computed when it is logged, so the log works offline and never changes when a food
/// is corrected later. Writes upload when online; the server recomputes <c>base_amount</c> for a unit as the app does.
/// </summary>
public static class FoodLog
{
    public static IReadOnlyList<string> Meals { get; } = ["breakfast", "lunch", "dinner", "snack"];

    /// <summary>The <c>entry_method</c> of a food chosen from a search or the recent list.</summary>
    public const string SearchEntry = "search";

    /// <summary>The <c>entry_method</c> of a food found by its barcode.</summary>
    public const string BarcodeEntry = "barcode";

    /// <summary>The <c>entry_method</c> of an entry copied from another meal or day.</summary>
    public const string CopyEntry = "copy";

    /// <summary>The units an amount may be entered in, for a food per 100 g or per 100 ml (the database's list).</summary>
    public static IReadOnlyList<string> UnitsFor(FoodBasis basis) => basis == FoodBasis.Mass
        ? ["g", "kg", "oz", "lb"]
        : ["ml", "l", "fl_oz", "cup", "tbsp", "tsp"];

    private const string EntrySelect =
        "SELECT id AS Id, logged_at AS LoggedAt, local_date AS LocalDate, meal AS Meal, entry_method AS EntryMethod, food_id AS FoodId, " +
        "name AS Name, brand AS Brand, quantity AS Quantity, quantity_unit AS QuantityUnit, portion_name AS PortionName, " +
        "basis AS Basis, base_amount AS BaseAmount, energy AS Energy, protein AS Protein, carbohydrate AS Carbohydrate, fat AS Fat, nutrients AS Nutrients, " +
        "incomplete_nutrients AS IncompleteNutrients, coalesce(is_estimate, 0) AS IsEstimate FROM food_log_entries ";

    private static readonly string DaySql =
        EntrySelect + "WHERE profile_id = ? AND local_date = ? ORDER BY " + WorkoutLog.Instant("logged_at") + ", id";

    /// <summary>The profile's entries for one day, in the order they were logged, now and after every change.</summary>
    public static IAsyncEnumerable<List<FoodLogEntryRow>> WatchDay(PowerSyncDatabase db, string profileId, DateOnly date, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Watch<FoodLogEntryRow>(DaySql, [profileId, Day(date)],
            new SQLWatchOptions { Signal = cancellationToken, TriggerImmediately = true });
    }

    public static Task<List<FoodLogEntryRow>> DayAsync(IPowerSyncDatabase db, string profileId, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.GetAll<FoodLogEntryRow>(DaySql, [profileId, Day(date)]);
    }

    private static readonly string RangeSql = DaySql
        .Replace("local_date = ?", "local_date BETWEEN ? AND ?", StringComparison.Ordinal)
        .Replace(" ORDER BY ", " ORDER BY local_date, ", StringComparison.Ordinal);

    /// <summary>
    /// The profile's entries from <paramref name="from"/> to <paramref name="to"/>, both included, by day and then in
    /// the order they were logged, now and after every change. <c>local_date</c> is <c>yyyy-MM-dd</c>, so text order is
    /// date order.
    /// </summary>
    public static IAsyncEnumerable<List<FoodLogEntryRow>> WatchRange(
        PowerSyncDatabase db, string profileId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Watch<FoodLogEntryRow>(RangeSql, [profileId, Day(from), Day(to)],
            new SQLWatchOptions { Signal = cancellationToken, TriggerImmediately = true });
    }

    public static Task<List<FoodLogEntryRow>> RangeAsync(IPowerSyncDatabase db, string profileId, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.GetAll<FoodLogEntryRow>(RangeSql, [profileId, Day(from), Day(to)]);
    }

    /// <summary>
    /// The nutrients in <paramref name="quantity"/> of a food: converted to g or ml of its basis
    /// (<see cref="FoodAmount.ToBase(double, Unit, FoodBasis)"/>), or a number of its named portions, then its per-100
    /// values scaled (<see cref="NutrientAmounts.ForAmount"/>).
    /// </summary>
    /// <param name="food">The food, as <see cref="FoodRow.ToFood"/> reads it.</param>
    /// <param name="quantity">The amount as entered: in <paramref name="unit"/>, or a number of portions.</param>
    /// <param name="unit">A unit code from <see cref="UnitsFor"/>, or null for a portion.</param>
    /// <param name="portionName">The portion's name when <paramref name="unit"/> is null.</param>
    /// <exception cref="ArgumentException">The amount, unit or portion doesn't fit the food.</exception>
    public static (double BaseAmount, NutrientAmounts Amounts) Compute(LoggableFood food, double quantity, string? unit, string? portionName)
    {
        ArgumentNullException.ThrowIfNull(food);
        if (!double.IsFinite(quantity) || quantity <= 0 || quantity > 100000)
        {
            throw new ArgumentException("Enter an amount more than 0.", nameof(quantity));
        }

        double baseAmount;
        if (unit is null)
        {
            var portion = food.Portions.FirstOrDefault(p => p.Name == portionName)
                ?? throw new ArgumentException("Choose one of the food's portions.", nameof(portionName));
            baseAmount = FoodAmount.ToBase(quantity, portion);
        }
        else
        {
            if (!UnitsFor(food.Basis).Contains(unit) || !Unit.TryParse(unit, out var parsed))
            {
                throw new ArgumentException(food.Basis == FoodBasis.Mass
                    ? "This food is listed by weight: enter a weight or one of its portions."
                    : "This food is listed by volume: enter a volume or one of its portions.", nameof(unit));
            }

            baseAmount = FoodAmount.ToBase(quantity, parsed, food.Basis);
        }

        return (baseAmount, food.Per100.ForAmount(baseAmount));
    }

    /// <summary>
    /// Logs an amount of a household food in a meal on <paramref name="date"/> (this device's calendar), recording
    /// how it was found (<see cref="SearchEntry"/> or <see cref="BarcodeEntry"/>).
    /// </summary>
    public static async Task<string> LogFoodAsync(
        IPowerSyncDatabase db, string profileId, string foodId, string meal, DateOnly date, double quantity, string? unit, string? portionName,
        TimeProvider clock, string entryMethod = SearchEntry)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        CheckMeal(meal);
        if (entryMethod is not (SearchEntry or BarcodeEntry))
        {
            throw new ArgumentException("A food is logged from a search or a barcode.", nameof(entryMethod));
        }

        var id = ExerciseLibrary.NewId(clock);
        await db.WriteTransaction(async tx =>
        {
            var row = await tx.GetOptional<FoodRow>(
                "SELECT id AS Id, household_id AS HouseholdId, source AS Source, name AS Name, brand AS Brand, barcode AS Barcode, basis AS Basis, " +
                "energy_100 AS Energy100, protein_100 AS Protein100, carbohydrate_100 AS Carbohydrate100, fat_100 AS Fat100, " +
                "nutrients_100 AS Nutrients100, portions AS Portions FROM foods WHERE id = ? AND household_id IS NOT NULL", [foodId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That food is no longer on this device.");
            var food = row.ToFood() ?? throw new InvalidOperationException("That food can't be read on this device.");
            var (baseAmount, amounts) = Compute(food, quantity, unit, portionName);
            var now = Timestamps.UtcNow(clock);
            await tx.Execute(
                "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, food_id, name, brand, quantity, " +
                "quantity_unit, portion_name, basis, base_amount, energy, protein, carbohydrate, fat, nutrients, incomplete_nutrients, " +
                "is_estimate, created_at, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, '[]', 0, ?, ?)",
                [id, profileId, LoggedAt(date, clock), Day(date), meal, entryMethod, food.Id, Trim(food.Name, 200), food.Brand is null ? null : Trim(food.Brand, 120),
                    quantity, unit ?? "portion", unit is null ? portionName : null, FoodBases.Code(food.Basis), baseAmount,
                    amounts[Nutrient.Energy], amounts[Nutrient.Protein], amounts[Nutrient.Carbohydrate], amounts[Nutrient.Fat],
                    OtherNutrientsJson(amounts), now, now]).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Logs calories and macronutrients without a food (<c>quick_add</c>). At least one value is needed; the others
    /// stay unknown.
    /// </summary>
    public static async Task<string> QuickAddAsync(
        IPowerSyncDatabase db, string profileId, string meal, DateOnly date, string? name,
        double? energy, double? protein, double? carbohydrate, double? fat, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        CheckMeal(meal);
        var label = CheckQuickAdd(new QuickAddValues(name, energy, protein, carbohydrate, fat));
        var id = ExerciseLibrary.NewId(clock);
        var now = Timestamps.UtcNow(clock);
        await db.Execute(
            "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, name, energy, protein, carbohydrate, fat, " +
            "nutrients, incomplete_nutrients, is_estimate, created_at, updated_at) VALUES (?, ?, ?, ?, ?, 'quick_add', ?, ?, ?, ?, ?, '{}', '[]', 0, ?, ?)",
            [id, profileId, LoggedAt(date, clock), Day(date), meal, label, energy, protein, carbohydrate, fat, now, now]).ConfigureAwait(false);
        return id;
    }

    /// <summary>The units a recipe is logged in: servings, or a weight of the finished dish when its weight is known.</summary>
    public static IReadOnlyList<string> RecipeUnits(bool weighed) => weighed ? ["serving", "g", "kg", "oz", "lb"] : ["serving"];

    /// <summary>
    /// The nutrients in an amount of a recipe: servings × its per-serving values (<see cref="NutrientTotal.Times"/>), or a
    /// weight of the dish × its values per 100 g (<see cref="NutrientAmounts.ForAmount"/>), which needs the dish's weight.
    /// Nutrients some ingredients didn't list stay marked as lower bounds.
    /// </summary>
    /// <exception cref="ArgumentException">The amount or unit doesn't fit the recipe.</exception>
    /// <exception cref="InvalidOperationException">An ingredient's food isn't on this device.</exception>
    public static (double? Grams, NutrientTotal Amounts) ComputeRecipe(RecipeDetail recipe, double quantity, string unit)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (!double.IsFinite(quantity) || quantity <= 0 || quantity > 100000)
        {
            throw new ArgumentException("Enter an amount more than 0.", nameof(quantity));
        }

        var nutrition = recipe.Nutrition()
            ?? throw new InvalidOperationException("Some of this recipe's ingredients haven't synced to this device yet.");
        if (unit == "serving")
        {
            return (null, nutrition.PerServing.Times(quantity));
        }

        if (!RecipeUnits(true).Contains(unit) || nutrition.Per100g is not { } per100)
        {
            throw new ArgumentException("This dish's weight isn't known: weigh it in the recipe, or log servings.", nameof(unit));
        }

        var grams = UnitCodes.Convert(quantity, unit, "g")!.Value;
        return (grams, per100 with { Amounts = per100.Amounts.ForAmount(grams) });
    }

    /// <summary>
    /// Logs an amount of a household recipe in a meal (<c>recipe</c>): a snapshot of its nutrients now, so editing the
    /// recipe later leaves the entry as it was.
    /// </summary>
    public static async Task<string> LogRecipeAsync(
        IPowerSyncDatabase db, string profileId, string recipeId, string meal, DateOnly date, double quantity, string unit, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(clock);
        CheckMeal(meal);
        var id = ExerciseLibrary.NewId(clock);
        await db.WriteTransaction(async tx =>
        {
            var recipe = await Recipes.RecipeAsync(tx, recipeId).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That recipe is no longer on this device.");
            var detail = new RecipeDetail(recipe, await Recipes.IngredientsAsync(tx, recipeId).ConfigureAwait(false));
            var (grams, total) = ComputeRecipe(detail, quantity, unit);
            var amounts = total.Amounts;
            var now = Timestamps.UtcNow(clock);
            await tx.Execute(
                "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, recipe_id, name, quantity, quantity_unit, " +
                "basis, base_amount, energy, protein, carbohydrate, fat, nutrients, incomplete_nutrients, is_estimate, created_at, updated_at) " +
                "VALUES (?, ?, ?, ?, ?, 'recipe', ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?, ?)",
                [id, profileId, LoggedAt(date, clock), Day(date), meal, recipe.Id, Trim(recipe.Name, 200), quantity, unit,
                    grams is null ? null : "g", grams, amounts[Nutrient.Energy], amounts[Nutrient.Protein], amounts[Nutrient.Carbohydrate],
                    amounts[Nutrient.Fat], OtherNutrientsJson(amounts), Recipes.IncompleteJson(amounts, total.Incomplete), now, now]).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// The units an entry's amount may be changed to: those of its basis, or servings for a recipe logged by the
    /// serving. None when it has no amount to scale from (a quick add).
    /// </summary>
    public static IReadOnlyList<string> EntryUnits(FoodLogEntryRow entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Quantity is not > 0)
        {
            return [];
        }

        return entry.QuantityUnit == "serving" ? ["serving"]
            : entry.BaseAmount is > 0 && FoodBases.TryParse(entry.Basis ?? "", out var basis) ? UnitsFor(basis)
            : [];
    }

    /// <summary>
    /// The portions an entry's amount may be counted in: the one it was logged in, holding what it held then, and the
    /// others its food has now. <paramref name="food"/> is null when it is no longer on this device.
    /// </summary>
    public static IReadOnlyList<FoodPortion> EntryPortions(FoodLogEntryRow entry, LoggableFood? food)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (EntryUnits(entry) is [] or ["serving"])
        {
            return [];
        }

        List<FoodPortion> portions = entry.QuantityUnit == "portion" && entry.PortionName is { } own
            ? [new FoodPortion(own, entry.BaseAmount!.Value / entry.Quantity!.Value)]
            : [];
        if (food is not null && food.Id == entry.FoodId && FoodBases.Code(food.Basis) == entry.Basis)
        {
            portions.AddRange(food.Portions.Where(p => p.Name != entry.PortionName));
        }

        return portions;
    }

    /// <summary>
    /// The entry's own snapshot scaled to another amount: its nutrients per 100 of the amount logged
    /// (<see cref="NutrientAmounts.Per100"/>), for the new one (<see cref="NutrientAmounts.ForAmount"/>). It never reads
    /// the food's current values, so a food corrected or deleted since leaves the entry's nutrition as it was logged.
    /// </summary>
    /// <exception cref="ArgumentException">The amount, unit or portion doesn't fit the entry.</exception>
    public static (double? BaseAmount, NutrientAmounts Amounts) Rescale(FoodLogEntryRow entry, LoggableFood? food, FoodLogAmount amount)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(amount);
        if (!double.IsFinite(amount.Quantity) || amount.Quantity <= 0 || amount.Quantity > 100000)
        {
            throw new ArgumentException("Enter an amount more than 0.", nameof(amount));
        }

        if (amount.Unit is null)
        {
            var portion = EntryPortions(entry, food).FirstOrDefault(p => p.Name == amount.PortionName)
                ?? throw new ArgumentException("Choose one of the listed portions or units.", nameof(amount));
            return Scaled(FoodAmount.ToBase(amount.Quantity, portion));
        }

        if (!EntryUnits(entry).Contains(amount.Unit))
        {
            throw new ArgumentException("That unit doesn't fit this entry.", nameof(amount));
        }

        if (amount.Unit == "serving")
        {
            return (null, entry.Amounts().Per100(entry.Quantity!.Value).ForAmount(amount.Quantity));
        }

        return Unit.TryParse(amount.Unit, out var unit) && FoodBases.TryParse(entry.Basis ?? "", out var basis)
            ? Scaled(FoodAmount.ToBase(amount.Quantity, unit, basis))
            : throw new ArgumentException("That unit doesn't fit this entry.", nameof(amount));

        (double?, NutrientAmounts) Scaled(double baseAmount) =>
            (baseAmount, entry.Amounts().Per100(entry.BaseAmount!.Value).ForAmount(baseAmount));
    }

    /// <summary>
    /// Saves an edited entry of the profile's: its meal and day, and either a new amount (<see cref="Rescale"/>) or, for
    /// a quick add, its name and values. What the edit leaves out stays exactly as logged. An entry moved to another day
    /// is timed as one newly logged there.
    /// </summary>
    /// <exception cref="ArgumentException">The edit doesn't fit the entry.</exception>
    /// <exception cref="InvalidOperationException">The entry is no longer on this device.</exception>
    public static async Task UpdateAsync(IPowerSyncDatabase db, string profileId, string id, FoodLogEdit edit, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(clock);
        CheckMeal(edit.Meal);
        var label = edit.Values is { } entered ? CheckQuickAdd(entered) : null;
        await db.WriteTransaction(async tx =>
        {
            var entry = await tx.GetOptional<FoodLogEntryRow>(EntrySelect + "WHERE id = ? AND profile_id = ?", [id, profileId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("That entry is no longer on this device.");
            var changes = new List<(string Column, object? Value)>();
            if (edit.Meal != entry.Meal)
            {
                changes.Add(("meal", edit.Meal));
            }

            if (Day(edit.Date) != entry.LocalDate)
            {
                changes.AddRange([("local_date", Day(edit.Date)), ("logged_at", LoggedAt(edit.Date, clock))]);
            }

            if (edit.Values is { } values)
            {
                if (entry.Quantity is not null)
                {
                    throw new ArgumentException("Only a quick add's values can be typed in.", nameof(edit));
                }

                changes.AddRange([("name", label), ("energy", values.Energy), ("protein", values.Protein),
                    ("carbohydrate", values.Carbohydrate), ("fat", values.Fat)]);
            }

            if (edit.Amount is { } amount)
            {
                var food = entry.FoodId is null
                    ? null
                    : (await tx.GetOptional<FoodRow>($"SELECT {FoodLibrary.Columns} FROM foods f WHERE f.id = ? AND f.household_id IS NOT NULL", [entry.FoodId])
                        .ConfigureAwait(false))?.ToFood();
                var (baseAmount, amounts) = Rescale(entry, food, amount);
                changes.AddRange([("quantity", amount.Quantity), ("quantity_unit", amount.Unit ?? "portion"),
                    ("portion_name", amount.Unit is null ? amount.PortionName : null), ("base_amount", baseAmount),
                    ("energy", amounts[Nutrient.Energy]), ("protein", amounts[Nutrient.Protein]),
                    ("carbohydrate", amounts[Nutrient.Carbohydrate]), ("fat", amounts[Nutrient.Fat]), ("nutrients", OtherNutrientsJson(amounts))]);
            }

            if (changes.Count > 0)
            {
                await tx.Execute(
                    $"UPDATE food_log_entries SET {string.Join(", ", changes.Select(c => c.Column + " = ?"))}, updated_at = ? WHERE id = ? AND profile_id = ?",
                    [.. changes.Select(c => c.Value), Timestamps.UtcNow(clock), id, profileId]).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the profile's entries <paramref name="entryIds"/>, in that order, to <paramref name="date"/>: into
    /// <paramref name="meal"/>, or each into its own meal when it is null (a whole day). A copy is a new entry with the
    /// original's name, amount and nutrient snapshot, so it works offline and holds what was logged even if the food or
    /// recipe has changed or gone since. All are copied or none. Returns the new entries' ids.
    /// </summary>
    /// <exception cref="ArgumentException">There is nothing to copy, or an entry is already in that meal on that day.</exception>
    /// <exception cref="InvalidOperationException">An entry is no longer on this device.</exception>
    public static async Task<IReadOnlyList<string>> CopyAsync(
        IPowerSyncDatabase db, string profileId, IReadOnlyList<string> entryIds, DateOnly date, string? meal, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(entryIds);
        ArgumentNullException.ThrowIfNull(clock);
        if (meal is not null)
        {
            CheckMeal(meal);
        }

        if (entryIds.Count == 0)
        {
            throw new ArgumentException("There is nothing to copy.");
        }

        return await db.WriteTransaction(tx => CopyEntriesAsync(tx, profileId, entryIds, date, meal, clock)).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies a whole day: its entries <paramref name="entryIds"/>, each into its own meal as <see cref="CopyAsync"/>
    /// does, and its water <paramref name="waterIds"/>, both in the order given. All are copied or none.
    /// </summary>
    /// <exception cref="ArgumentException">There is nothing to copy, or it is already on that day.</exception>
    /// <exception cref="InvalidOperationException">An entry is no longer on this device.</exception>
    public static async Task CopyDayAsync(
        IPowerSyncDatabase db, string profileId, IReadOnlyList<string> entryIds, IReadOnlyList<string> waterIds, DateOnly date, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(profileId);
        ArgumentNullException.ThrowIfNull(entryIds);
        ArgumentNullException.ThrowIfNull(waterIds);
        ArgumentNullException.ThrowIfNull(clock);
        if (entryIds.Count + waterIds.Count == 0)
        {
            throw new ArgumentException("There is nothing to copy.");
        }

        await db.WriteTransaction(async tx =>
        {
            await CopyEntriesAsync(tx, profileId, entryIds, date, null, clock).ConfigureAwait(false);
            await WaterLog.CopyAsync(tx, profileId, waterIds, date, clock).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<string>> CopyEntriesAsync(
        ITransaction tx, string profileId, IReadOnlyList<string> entryIds, DateOnly date, string? meal, TimeProvider clock)
    {
        var ids = new List<string>();
        var loggedAt = await NextLoggedAtAsync(tx, profileId, date, clock).ConfigureAwait(false);
        var now = Timestamps.UtcNow(clock);
        foreach (var entryId in entryIds)
        {
            var entry = await tx.GetOptional<FoodLogEntryRow>(EntrySelect + "WHERE id = ? AND profile_id = ?", [entryId, profileId]).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Some of these entries are no longer on this device.");
            var into = meal ?? entry.Meal;
            if (entry.LocalDate == Day(date) && entry.Meal == into)
            {
                throw new ArgumentException(meal is null ? "Choose another day to copy to." : "Choose another day or meal to copy to.");
            }

            var id = ExerciseLibrary.NewId(clock);
            await tx.Execute(
                "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, food_id, recipe_id, name, brand, quantity, " +
                "quantity_unit, portion_name, basis, base_amount, energy, protein, carbohydrate, fat, nutrients, incomplete_nutrients, is_estimate, " +
                "created_at, updated_at) " +
                "SELECT ?, profile_id, ?, ?, ?, ?, food_id, recipe_id, name, brand, quantity, quantity_unit, portion_name, basis, base_amount, " +
                "energy, protein, carbohydrate, fat, coalesce(nutrients, '{}'), coalesce(incomplete_nutrients, '[]'), coalesce(is_estimate, 0), ?, ? " +
                "FROM food_log_entries WHERE id = ? AND profile_id = ?",
                [id, Timestamps.Utc(loggedAt.AddMilliseconds(ids.Count)), Day(date), into, CopyEntry, now, now, entryId, profileId]).ConfigureAwait(false);
            ids.Add(id);
        }
        return ids;
    }

    /// <summary>
    /// When the first of several entries added together to <paramref name="date"/> is logged; the caller puts the rest a
    /// millisecond apart, so the day lists them in their order. It is after everything already logged that day: on another
    /// day every logging starts at noon, so adding the same meal twice there would otherwise interleave the two.
    /// </summary>
    internal static async Task<DateTimeOffset> NextLoggedAtAsync(ITransaction tx, string profileId, DateOnly date, TimeProvider clock, string table = "food_log_entries")
    {
        var loggedAt = LoggedAtInstant(date, clock);
        var latest = await tx.GetOptional<LoggedAtOnly>(
            $"SELECT logged_at AS LoggedAt FROM {table} WHERE profile_id = ? AND local_date = ? " +
            $"ORDER BY {WorkoutLog.Instant("logged_at")} DESC LIMIT 1", [profileId, Day(date)]).ConfigureAwait(false);
        return latest?.LoggedAt is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var last)
            && last >= loggedAt
            ? last.AddMilliseconds(1)
            : loggedAt;
    }

    private sealed class LoggedAtOnly : IFromRow<LoggedAtOnly>
    {
        public string? LoggedAt { get; set; }

        public static LoggedAtOnly FromRow(IQueryRow row) => new()
        {
            LoggedAt = row.GetStringOrNull("LoggedAt"),
        };
    }

    public static Task DeleteAsync(IPowerSyncDatabase db, string profileId, string id)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Execute("DELETE FROM food_log_entries WHERE id = ? AND profile_id = ?", [id, profileId]);
    }

    /// <summary>
    /// The day's total (<see cref="NutrientTotal.Sum"/>): a nutrient some entries recorded and others didn't, or that
    /// an entry marks as a lower bound, is incomplete, so the total is only a lower bound.
    /// </summary>
    public static NutrientTotal Total(IReadOnlyList<FoodLogEntryRow> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sum = NutrientTotal.Sum(entries.Select(e => e.Amounts()));
        var marked = entries.SelectMany(e => e.Incomplete()).Where(sum.Amounts.Values.ContainsKey);
        return sum with { Incomplete = sum.Incomplete.Concat(marked).ToHashSet(StringComparer.Ordinal) };
    }

    /// <summary>
    /// When an entry was logged: now for today; noon on another day, so an entry added for yesterday sorts within
    /// that day.
    /// </summary>
    private static string LoggedAt(DateOnly date, TimeProvider clock) => Timestamps.Utc(LoggedAtInstant(date, clock));

    /// <summary>The instant <see cref="LoggedAt"/> writes.</summary>
    internal static DateTimeOffset LoggedAtInstant(DateOnly date, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        if (date == today)
        {
            return clock.GetUtcNow();
        }

        var zone = clock.LocalTimeZone;
        var noon = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(noon, zone), TimeSpan.Zero);
    }

    /// <summary>The quick add's name as stored; throws when its values can't be.</summary>
    private static string CheckQuickAdd(QuickAddValues entered)
    {
        double?[] values = [entered.Energy, entered.Protein, entered.Carbohydrate, entered.Fat];
        if (values.All(v => v is null))
        {
            throw new ArgumentException("Enter calories or at least one macronutrient.");
        }

        if (values.Any(v => v is { } x && (!double.IsFinite(x) || x < 0 || x > 100000)))
        {
            throw new ArgumentException("Calories and macronutrients can't be negative.");
        }

        var label = string.IsNullOrWhiteSpace(entered.Name) ? "Quick add" : entered.Name.Trim();
        return label.Length <= 200 ? label : throw new ArgumentException("Keep the name to 200 characters.");
    }

    internal static void CheckMeal(string meal)
    {
        if (!Meals.Contains(meal))
        {
            throw new ArgumentException("Choose breakfast, lunch, dinner or a snack.", nameof(meal));
        }
    }

    private static string OtherNutrientsJson(NutrientAmounts amounts)
    {
        var json = new JsonObject();
        foreach (var (code, amount) in amounts.Values.Where(kv => !FoodRow.IsMacro(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            json[code] = amount;
        }

        return json.ToJsonString();
    }

    internal static string Trim(string text, int max) => text.Trim() is var t && t.Length > max ? t[..max] : t;

    internal static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Reads the nutrient maps and portion lists synced rows store as JSON text, tolerating malformed values.</summary>
internal static class FoodJson
{
    public static IEnumerable<KeyValuePair<string, double>> NutrientMap(string? json)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(json))
        {
            return map;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return map;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (NutrientAmounts.IsValidCode(property.Name) && property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetDouble(out var v) && double.IsFinite(v) && v >= 0)
                {
                    map[property.Name] = v;
                }
            }
        }
        catch (JsonException)
        {
            map.Clear();
        }

        return map;
    }

    public static IReadOnlyList<FoodPortion> Portions(string? json)
    {
        var portions = new List<FoodPortion>();
        if (string.IsNullOrEmpty(json))
        {
            return portions;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return portions;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString())
                    && item.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number
                    && amount.TryGetDouble(out var a) && double.IsFinite(a) && a > 0
                    && portions.TrueForAll(p => p.Name != name.GetString()))
                {
                    portions.Add(new FoodPortion(name.GetString()!, a));
                }
            }
        }
        catch (JsonException)
        {
            portions.Clear();
        }

        return portions;
    }

    public static IReadOnlyList<string> Codes(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array
                ? [.. document.RootElement.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String && NutrientAmounts.IsValidCode(e.GetString()))
                    .Select(e => e.GetString()!).Distinct(StringComparer.Ordinal)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
