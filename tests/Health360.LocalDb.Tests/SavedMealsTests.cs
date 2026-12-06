using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.LocalDb.Tests.Support;

namespace Health360.LocalDb.Tests;

public sealed class SavedMealsTests
{
    private const string Profile = "10000000-0000-7000-8000-000000000001";
    private const string Other = "10000000-0000-7000-8000-000000000002";
    private const string Household = "20000000-0000-7000-8000-000000000001";
    private static readonly DateOnly Day = new(2026, 11, 7);
    private readonly ZonedClock clock = new(new DateTimeOffset(2026, 11, 7, 18, 30, 0, TimeSpan.Zero), TimeZoneInfo.Utc, TimeSpan.FromSeconds(1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FoodInput Granola() =>
        new("Granola", "Oat Co", FoodBasis.Mass, 30, 130, 3, 20, null, [new PortionInput("1 cup", 110)]);

    private static async Task<TestDatabase> OpenAsync()
    {
        var t = await TestDatabase.OpenAsync();
        await t.SeedProfileAsync(Profile);
        await t.SeedProfileAsync(Other, "user-b");
        await t.Db.WriteTransaction(async tx =>
        {
            await tx.Execute("INSERT INTO households (id, name) VALUES (?, 'Home')", [Household]);
            await tx.Execute("INSERT INTO household_members (id, household_id, profile_id) VALUES ('m1', ?, ?)", [Household, Profile]);
            await tx.Execute("DELETE FROM ps_crud");
        });
        return t;
    }

    /// <summary>Breakfast: granola by a portion, then a quick-add coffee with only its energy known.</summary>
    private async Task<(string FoodId, string[] Entries)> LogBreakfastAsync(TestDatabase t)
    {
        var foodId = await FoodLibrary.AddAsync(t.Db, Household, Granola(), clock);
        var granola = await FoodLog.LogFoodAsync(t.Db, Profile, foodId, "breakfast", Day, 0.5, null, "1 cup", clock);
        var coffee = await FoodLog.QuickAddAsync(t.Db, Profile, "breakfast", Day, "Coffee", 5, null, null, null, clock);
        return (foodId, [granola, coffee]);
    }

    [Fact]
    public async Task A_saved_meal_keeps_the_entries_snapshots_and_logs_them_again_in_order_on_another_day()
    {
        await using var t = await OpenAsync();
        var (foodId, entries) = await LogBreakfastAsync(t);
        var savedId = await SavedMeals.SaveAsync(t.Db, Profile, "  Weekday breakfast ", entries, clock);

        // A later correction to the food leaves the saved meal as it was saved.
        await t.Db.Execute("UPDATE foods SET energy_100 = 1 WHERE id = ?", [foodId]);
        await t.ReopenAsync();
        var saved = Assert.Single(await SavedMeals.SearchAsync(t.Db, Profile, null, 20));
        Assert.Equal((savedId, "Weekday breakfast"), (saved.Meal.Id, saved.Meal.Name));
        Assert.Equal(["Granola", "Coffee"], saved.Items.Select(i => i.Name));
        var granolaKcal = 0.5 * 110 * (130 * 100 / 30.0) / 100;
        Assert.Equal(granolaKcal, saved.Items[0].Energy);
        // Totalled as a day is: protein is known for the granola only, so it is a lower bound.
        var total = saved.Total();
        Assert.Equal(granolaKcal + 5, total.Amounts[Nutrient.Energy]);
        Assert.Contains(Nutrient.Protein.Code, total.Incomplete);

        var next = Day.AddDays(1);
        var logged = await SavedMeals.LogAsync(t.Db, Profile, savedId, "lunch", next, clock);
        var day = await FoodLog.DayAsync(t.Db, Profile, next);
        Assert.Equal(logged, day.Select(e => e.Id));
        Assert.All(day, e => Assert.Equal(("lunch", SavedMeals.SavedMealEntry), (e.Meal, e.EntryMethod)));
        Assert.Equal(["Granola", "Coffee"], day.Select(e => e.Name));
        Assert.Equal((foodId, 0.5, "portion", "1 cup", granolaKcal), (day[0].FoodId, day[0].Quantity!.Value, day[0].QuantityUnit, day[0].PortionName, day[0].Energy!.Value));
        Assert.Equal(("Coffee", (double?)null, 5.0), (day[1].Name, day[1].Quantity, day[1].Energy!.Value));
        // The original day is unchanged.
        Assert.Equal(entries, (await FoodLog.DayAsync(t.Db, Profile, Day)).Select(e => e.Id));
    }

    [Fact]
    public async Task Saved_meals_and_their_items_upload_with_JSON_and_boolean_columns_and_deletes_upload_too()
    {
        await using var t = await OpenAsync();
        var (_, entries) = await LogBreakfastAsync(t);
        await Uploads.UploadPendingAsync(t.Db, new FakeWriter(), clock, cancellationToken: Ct);
        var savedId = await SavedMeals.SaveAsync(t.Db, Profile, "Breakfast", entries, clock);
        var writer = new FakeWriter();
        await Uploads.UploadPendingAsync(t.Db, writer, clock, cancellationToken: Ct);

        var meal = Assert.Single(writer.Writes, w => w.Table == "saved_meals");
        Assert.Equal(("PUT", savedId, Profile, "Breakfast"),
            (meal.Op, meal.Id, meal.Data!["profile_id"]!.GetValue<string>(), meal.Data["name"]!.GetValue<string>()));
        var items = writer.Writes.Where(w => w.Table == "saved_meal_items").ToList();
        Assert.Equal([0, 1], items.Select(i => i.Data!["position"]!.GetValue<int>()));
        Assert.All(items, i => Assert.Equal(savedId, i.Data!["saved_meal_id"]!.GetValue<string>()));
        Assert.Equal(System.Text.Json.JsonValueKind.Object, items[0].Data!["nutrients"]!.GetValueKind());
        Assert.Equal(System.Text.Json.JsonValueKind.Array, items[0].Data!["incomplete_nutrients"]!.GetValueKind());
        Assert.False(items[0].Data!["is_estimate"]!.GetValue<bool>());
        Assert.Equal(55, items[0].Data!["base_amount"]!.GetValue<double>());
        // The saved meal goes up before its items, so the items' foreign key finds it.
        Assert.True(writer.Writes.IndexOf(meal) < writer.Writes.IndexOf(items[0]));

        writer.Writes.Clear();
        await SavedMeals.DeleteAsync(t.Db, Profile, savedId);
        await Uploads.UploadPendingAsync(t.Db, writer, clock, cancellationToken: Ct);
        Assert.Equal(["saved_meal_items", "saved_meal_items", "saved_meals"], writer.Writes.Select(w => w.Table));
        Assert.All(writer.Writes, w => Assert.Equal("DELETE", w.Op));
        Assert.Empty(await SavedMeals.SearchAsync(t.Db, Profile, null, 20));
        // Entries already logged stay.
        Assert.Equal(2, (await FoodLog.DayAsync(t.Db, Profile, Day)).Length);
    }

    [Fact]
    public async Task Search_matches_every_word_of_the_name_and_only_the_profiles_own_meals()
    {
        await using var t = await OpenAsync();
        var (_, entries) = await LogBreakfastAsync(t);
        await SavedMeals.SaveAsync(t.Db, Profile, "Weekday breakfast", entries, clock);
        await SavedMeals.SaveAsync(t.Db, Profile, "Coffee only", [entries[1]], clock);
        await t.Db.Execute("INSERT INTO saved_meals (id, profile_id, name, item_count) VALUES ('theirs', ?, 'Weekday brunch', 1)", [Other]);

        Assert.Equal(["Coffee only", "Weekday breakfast"], (await SavedMeals.SearchAsync(t.Db, Profile, "", 20)).Select(m => m.Meal.Name));
        Assert.Equal(["Weekday breakfast"], (await SavedMeals.SearchAsync(t.Db, Profile, "break week", 20)).Select(m => m.Meal.Name));
        Assert.Empty(await SavedMeals.SearchAsync(t.Db, Profile, "brunch", 20));
        Assert.Empty(await SavedMeals.SearchAsync(t.Db, Profile, "100%", 20));
    }

    [Fact]
    public async Task A_meal_needs_a_name_and_entries_of_the_profiles_own_that_are_still_here()
    {
        await using var t = await OpenAsync();
        var (_, entries) = await LogBreakfastAsync(t);
        var theirs = await FoodLog.QuickAddAsync(t.Db, Other, "breakfast", Day, "Tea", 2, null, null, null, clock);

        await Assert.ThrowsAsync<ArgumentException>(() => SavedMeals.SaveAsync(t.Db, Profile, "  ", entries, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => SavedMeals.SaveAsync(t.Db, Profile, new string('x', 121), entries, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => SavedMeals.SaveAsync(t.Db, Profile, "Empty", [], clock));
        await Assert.ThrowsAsync<ArgumentException>(() => SavedMeals.SaveAsync(t.Db, Profile, "Twice", [entries[0], entries[0]], clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SavedMeals.SaveAsync(t.Db, Profile, "Theirs", [entries[0], theirs], clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SavedMeals.SaveAsync(t.Db, Profile, "Gone", ["not-here"], clock));
        Assert.Empty(await SavedMeals.SearchAsync(t.Db, Profile, null, 20));
    }

    [Fact]
    public async Task Logging_needs_the_meal_and_its_items_on_this_device_and_a_meal_slot()
    {
        await using var t = await OpenAsync();
        var (_, entries) = await LogBreakfastAsync(t);
        var savedId = await SavedMeals.SaveAsync(t.Db, Profile, "Breakfast", entries, clock);
        // As the me stream may bring a saved meal down before its items, or with only some of them.
        await t.Db.Execute("INSERT INTO saved_meals (id, profile_id, name, item_count) VALUES ('bare', ?, 'Synced first', 2)", [Profile]);
        await t.Db.Execute("INSERT INTO saved_meals (id, profile_id, name, item_count) VALUES ('part', ?, 'Half synced', 2)", [Profile]);
        await t.Db.Execute("INSERT INTO saved_meal_items (id, profile_id, saved_meal_id, position, name, energy) VALUES ('p1', ?, 'part', 0, 'Toast', 80)", [Profile]);

        await Assert.ThrowsAsync<ArgumentException>(() => SavedMeals.LogAsync(t.Db, Profile, savedId, "brunch", Day, clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SavedMeals.LogAsync(t.Db, Other, savedId, "lunch", Day, clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SavedMeals.LogAsync(t.Db, Profile, "bare", "lunch", Day, clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SavedMeals.LogAsync(t.Db, Profile, "part", "lunch", Day, clock));
        var listed = await SavedMeals.SearchAsync(t.Db, Profile, null, 20);
        Assert.Equal([("Breakfast", true), ("Half synced", false), ("Synced first", false)], listed.Select(m => (m.Meal.Name, m.Complete)));
        Assert.Equal(2, (await FoodLog.DayAsync(t.Db, Profile, Day)).Length);
    }

    [Fact]
    public async Task Logging_a_meal_twice_on_another_day_keeps_each_copy_in_the_saved_order()
    {
        await using var t = await OpenAsync();
        var (_, entries) = await LogBreakfastAsync(t);
        var savedId = await SavedMeals.SaveAsync(t.Db, Profile, "Breakfast", entries, clock);
        var past = Day.AddDays(-3);

        var first = await SavedMeals.LogAsync(t.Db, Profile, savedId, "breakfast", past, clock);
        var second = await SavedMeals.LogAsync(t.Db, Profile, savedId, "breakfast", past, clock);

        Assert.Equal([.. first, .. second], (await FoodLog.DayAsync(t.Db, Profile, past)).Select(e => e.Id));
    }

    private sealed class ZonedClock(DateTimeOffset start, TimeZoneInfo zone, TimeSpan step) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow()
        {
            var current = now;
            now += step;
            return current;
        }

        public override TimeZoneInfo LocalTimeZone => zone;
    }
}
