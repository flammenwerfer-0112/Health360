using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.LocalDb.Tests.Support;

namespace Health360.LocalDb.Tests;

/// <summary>Copying a meal or day, favorites and water, in a real PowerSync database, and what they upload.</summary>
public sealed class FoodCopyFavoritesWaterTests
{
    private const string Profile = "10000000-0000-7000-8000-000000000001";
    private const string Other = "10000000-0000-7000-8000-000000000002";
    private const string Household = "20000000-0000-7000-8000-000000000001";
    private static readonly DateOnly Day = new(2026, 11, 7);
    private readonly ZonedClock clock = new(new DateTimeOffset(2026, 11, 7, 18, 30, 0, TimeSpan.Zero), TimeZoneInfo.Utc, TimeSpan.FromSeconds(1));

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

    private Task<string> AddFoodAsync(TestDatabase t, string name) =>
        FoodLibrary.AddAsync(t.Db, Household, new FoodInput(name, "Oat Co", FoodBasis.Mass, 100, 400, 10, 60, null, [new PortionInput("1 cup", 110)]), clock);

    private async Task<List<FakeWriter.Write>> UploadAsync(TestDatabase t)
    {
        var writer = new FakeWriter();
        await Uploads.UploadPendingAsync(t.Db, writer, clock, cancellationToken: TestContext.Current.CancellationToken);
        return writer.Writes;
    }

    private Task<string> CoffeeAsync(TestDatabase t, string meal = "breakfast", string profile = Profile) =>
        FoodLog.QuickAddAsync(t.Db, profile, meal, Day, "Coffee", 5, null, null, null, clock);

    [Fact]
    public async Task A_copied_meal_keeps_its_snapshots_after_the_food_is_changed_and_deleted()
    {
        await using var t = await OpenAsync();
        var food = await AddFoodAsync(t, "Granola");
        var granola = await FoodLog.LogFoodAsync(t.Db, Profile, food, "breakfast", Day, 0.5, null, "1 cup", clock);
        var coffee = await CoffeeAsync(t);
        await t.Db.Execute("UPDATE food_log_entries SET incomplete_nutrients = '[\"protein\"]', nutrients = '{\"fiber\":3}', is_estimate = 1 WHERE id = ?", [granola]);
        await FoodLibrary.DeleteAsync(t.Db, food);
        await UploadAsync(t);

        var tomorrow = Day.AddDays(1);
        var ids = await FoodLog.CopyAsync(t.Db, Profile, [granola, coffee], tomorrow, "lunch", clock);

        var copies = await FoodLog.DayAsync(t.Db, Profile, tomorrow);
        Assert.Equal(ids, copies.Select(e => e.Id));
        Assert.All(copies, e => Assert.Equal(("lunch", FoodLog.CopyEntry), (e.Meal, e.EntryMethod)));
        Assert.Equal(("Granola", "Oat Co", food, 0.5, "portion", "1 cup", "g", 55.0, 220.0),
            (copies[0].Name, copies[0].Brand, copies[0].FoodId, copies[0].Quantity!.Value, copies[0].QuantityUnit, copies[0].PortionName, copies[0].Basis,
                copies[0].BaseAmount!.Value, copies[0].Energy!.Value));
        Assert.Null(copies[0].Fat);
        Assert.Equal(["protein"], copies[0].Incomplete());
        Assert.Equal((3.0, 1L), (copies[0].Amounts().Values["fiber"], copies[0].IsEstimate));
        Assert.Equal(("Coffee", (double?)null, 5.0), (copies[1].Name, copies[1].Quantity, copies[1].Energy!.Value));
        // The originals are untouched.
        Assert.Equal([granola, coffee], (await FoodLog.DayAsync(t.Db, Profile, Day)).Select(e => e.Id));

        var writes = await UploadAsync(t);
        Assert.Equal(ids, writes.Select(w => w.Id));
        Assert.All(writes, w => Assert.Equal(("food_log_entries", "PUT", "copy"), (w.Table, w.Op, w.Data!["entry_method"]!.GetValue<string>())));
        Assert.Equal(System.Text.Json.JsonValueKind.Object, writes[0].Data!["nutrients"]!.GetValueKind());
        Assert.True(writes[0].Data!["is_estimate"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_copied_day_keeps_each_meal_and_a_second_copy_comes_after_the_first()
    {
        await using var t = await OpenAsync();
        string[] entries = [await CoffeeAsync(t), await CoffeeAsync(t, "dinner")];
        var yesterday = Day.AddDays(-1);

        var first = await FoodLog.CopyAsync(t.Db, Profile, entries, yesterday, null, clock);
        var second = await FoodLog.CopyAsync(t.Db, Profile, entries, yesterday, null, clock);

        var copies = await FoodLog.DayAsync(t.Db, Profile, yesterday);
        Assert.Equal([.. first, .. second], copies.Select(e => e.Id));
        Assert.Equal(["breakfast", "dinner", "breakfast", "dinner"], copies.Select(e => e.Meal));
    }

    [Fact]
    public async Task A_copy_that_cannot_be_made_adds_nothing()
    {
        await using var t = await OpenAsync();
        var mine = await CoffeeAsync(t);
        var theirs = await CoffeeAsync(t, profile: Other);
        var tomorrow = Day.AddDays(1);

        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyAsync(t.Db, Profile, [], tomorrow, null, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyAsync(t.Db, Profile, [mine], tomorrow, "brunch", clock));
        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyAsync(t.Db, Profile, [mine], Day, null, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyAsync(t.Db, Profile, [mine], Day, "breakfast", clock));
        // Another profile's entry isn't copied, and the one before it is rolled back.
        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodLog.CopyAsync(t.Db, Profile, [mine, theirs], tomorrow, null, clock));
        Assert.Empty(await FoodLog.DayAsync(t.Db, Profile, tomorrow));

        // The same day in another meal is a copy like any other.
        await FoodLog.CopyAsync(t.Db, Profile, [mine], Day, "snack", clock);
        Assert.Equal(["breakfast", "snack"], (await FoodLog.DayAsync(t.Db, Profile, Day)).Select(e => e.Meal));
    }

    [Fact]
    public async Task Favorites_are_the_profiles_own_listed_by_name_and_left_out_of_the_recent_foods()
    {
        await using var t = await OpenAsync();
        var oats = await AddFoodAsync(t, "Oats");
        var bread = await AddFoodAsync(t, "Bread");
        var recipe = await Recipes.CreateAsync(t.Db, Household, new RecipeInput("Porridge", 2, null, null, [new RecipeIngredientInput(null, oats, 80, "g", null)]), clock);
        await FoodLog.LogFoodAsync(t.Db, Profile, oats, "breakfast", Day, 50, "g", null, clock);
        await FoodLog.LogFoodAsync(t.Db, Profile, bread, "breakfast", Day, 50, "g", null, clock);
        await UploadAsync(t);

        await FoodFavorites.SetFoodAsync(t.Db, Profile, oats, true, clock);
        await FoodFavorites.SetFoodAsync(t.Db, Profile, oats, true, clock);
        await FoodFavorites.SetRecipeAsync(t.Db, Profile, recipe, true, clock);

        Assert.Equal([oats], (await FoodFavorites.FoodsAsync(t.Db, Profile)).Select(f => f.Id));
        Assert.Equal([recipe], (await FoodFavorites.RecipesAsync(t.Db, Profile)).Select(r => r.Id));
        Assert.Empty(await FoodFavorites.FoodsAsync(t.Db, Other));
        Assert.Equal([bread], (await FoodLibrary.RecentAsync(t.Db, Profile, 8)).Select(f => f.Id));

        // Marked twice, uploaded once, with the id the server derives.
        var writes = await UploadAsync(t);
        Assert.Equal(
            [("PUT", FoodFavorite.IdForFood(Guid.Parse(Profile), Guid.Parse(oats)).ToString("D")),
             ("PUT", FoodFavorite.IdForRecipe(Guid.Parse(Profile), Guid.Parse(recipe)).ToString("D"))],
            writes.Select(w => (w.Op, w.Id)));
        Assert.All(writes, w => Assert.Equal("food_favorites", w.Table));
        Assert.Equal(oats, writes[0].Data!["food_id"]!.GetValue<string>());

        await FoodFavorites.SetFoodAsync(t.Db, Profile, oats, false, clock);
        Assert.Empty(await FoodFavorites.FoodsAsync(t.Db, Profile));
        Assert.Equal("DELETE", Assert.Single(await UploadAsync(t)).Op);
    }

    [Fact]
    public async Task A_copied_day_brings_its_water_in_order_and_all_or_nothing()
    {
        await using var t = await OpenAsync();
        var coffee = await CoffeeAsync(t);
        string[] water = [await WaterLog.AddAsync(t.Db, Profile, Day, 8, "fl_oz", clock), await WaterLog.AddAsync(t.Db, Profile, Day, 0.5, "l", clock)];
        var theirs = await WaterLog.AddAsync(t.Db, Other, Day, 1, "l", clock);
        var tomorrow = Day.AddDays(1);
        await WaterLog.AddAsync(t.Db, Profile, tomorrow, 1, "cup", clock);
        await UploadAsync(t);

        // Someone else's water fails the whole copy, the food before it included.
        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodLog.CopyDayAsync(t.Db, Profile, [coffee], [theirs], tomorrow, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyDayAsync(t.Db, Profile, [], water, Day, clock));
        await Assert.ThrowsAsync<ArgumentException>(() => FoodLog.CopyDayAsync(t.Db, Profile, [], [], tomorrow, clock));
        Assert.Empty(await FoodLog.DayAsync(t.Db, Profile, tomorrow));
        Assert.Single(await WaterLog.DayAsync(t.Db, Profile, tomorrow));

        await FoodLog.CopyDayAsync(t.Db, Profile, [coffee], water, tomorrow, clock);
        Assert.Equal("Coffee", Assert.Single(await FoodLog.DayAsync(t.Db, Profile, tomorrow)).Name);
        Assert.Equal([(1.0, "cup"), (8.0, "fl_oz"), (0.5, "l")], (await WaterLog.DayAsync(t.Db, Profile, tomorrow)).Select(e => (e.Volume, e.VolumeUnit)));
        Assert.Equal(water, (await WaterLog.DayAsync(t.Db, Profile, Day)).Select(e => e.Id));
        Assert.Equal(["food_log_entries", "water_entries", "water_entries"], (await UploadAsync(t)).Select(w => w.Table));

        // A day with only water can be copied too.
        await FoodLog.CopyDayAsync(t.Db, Profile, [], water, Day.AddDays(2), clock);
        Assert.Equal(2, (await WaterLog.DayAsync(t.Db, Profile, Day.AddDays(2))).Count);
    }

    [Fact]
    public async Task A_saved_meal_is_a_favorite_until_it_is_unmarked_or_deleted()
    {
        await using var t = await OpenAsync();
        string[] entries = [await CoffeeAsync(t), await CoffeeAsync(t)];
        var meal = await SavedMeals.SaveAsync(t.Db, Profile, "Two coffees", entries, clock);
        await UploadAsync(t);

        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodFavorites.SetSavedMealAsync(t.Db, Other, meal, true, clock));
        await FoodFavorites.SetSavedMealAsync(t.Db, Profile, meal, true, clock);
        var favorite = Assert.Single(await FoodFavorites.SavedMealsAsync(t.Db, Profile));
        Assert.Equal((meal, "Two coffees", true, 10.0), (favorite.Meal.Id, favorite.Meal.Name, favorite.Complete, favorite.Total().Amounts.Values["energy"]));
        var put = Assert.Single(await UploadAsync(t));
        Assert.Equal(("food_favorites", "PUT", FoodFavorite.IdForSavedMeal(Guid.Parse(Profile), Guid.Parse(meal)).ToString("D"), meal),
            (put.Table, put.Op, put.Id, put.Data!["saved_meal_id"]!.GetValue<string>()));

        await FoodFavorites.SetSavedMealAsync(t.Db, Profile, meal, false, clock);
        Assert.Empty(await FoodFavorites.SavedMealsAsync(t.Db, Profile));

        // Deleting the meal takes its mark with it.
        await FoodFavorites.SetSavedMealAsync(t.Db, Profile, meal, true, clock);
        await UploadAsync(t);
        await SavedMeals.DeleteAsync(t.Db, Profile, meal);
        Assert.Contains(await UploadAsync(t), w => w is { Table: "food_favorites", Op: "DELETE" });
    }

    [Fact]
    public async Task A_water_target_is_one_row_replaced_whole_and_removed()
    {
        await using var t = await OpenAsync();
        Assert.Equal("c6705d88-096c-870c-907f-ee5e011db941", WaterTargetStore.IdFor("0190a0b0-0000-7000-8000-000000000001"));
        Assert.Null(await WaterTargetStore.GetAsync(t.Db, Profile));

        await WaterTargetStore.SaveAsync(t.Db, Profile, 64, "fl_oz", clock);
        await WaterTargetStore.SaveAsync(t.Db, Profile, 2.5, "l", clock);
        var target = (await WaterTargetStore.GetAsync(t.Db, Profile))!;
        Assert.Equal((2.5, "l", 2500.0), (target.Volume, target.VolumeUnit, target.VolumeMl));
        Assert.Null(await WaterTargetStore.GetAsync(t.Db, Other));
        // Whole-row PUTs, never a PATCH that would fail once another device had removed the target.
        Assert.All(await UploadAsync(t), w => Assert.Equal(("water_targets", "PUT", WaterTargetStore.IdFor(Profile)), (w.Table, w.Op, w.Id)));

        await Assert.ThrowsAsync<ArgumentException>(() => WaterTargetStore.SaveAsync(t.Db, Profile, 0, "l", clock));
        await Assert.ThrowsAsync<ArgumentException>(() => WaterTargetStore.SaveAsync(t.Db, Profile, 64, "l", clock));
        await Assert.ThrowsAsync<ArgumentException>(() => WaterTargetStore.SaveAsync(t.Db, Profile, 2, "kg", clock));
        Assert.Equal(2.5, (await WaterTargetStore.GetAsync(t.Db, Profile))!.Volume);

        await WaterTargetStore.DeleteAsync(t.Db, Profile);
        Assert.Null(await WaterTargetStore.GetAsync(t.Db, Profile));
    }

    [Fact]
    public async Task A_favorite_whose_food_is_gone_is_not_listed_and_a_missing_food_cannot_be_marked()
    {
        await using var t = await OpenAsync();
        var bread = await AddFoodAsync(t, "Bread");
        await FoodFavorites.SetFoodAsync(t.Db, Profile, bread, true, clock);
        await FoodLibrary.DeleteAsync(t.Db, bread);

        Assert.Empty(await FoodFavorites.FoodsAsync(t.Db, Profile));
        await FoodFavorites.SetFoodAsync(t.Db, Profile, bread, false, clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodFavorites.SetFoodAsync(t.Db, Profile, bread, true, clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodFavorites.SetRecipeAsync(t.Db, Profile, bread, true, clock));
    }

    [Fact]
    public async Task Water_is_stored_as_entered_with_its_ml_on_its_day_and_uploads()
    {
        await using var t = await OpenAsync();
        var glass = await WaterLog.AddAsync(t.Db, Profile, Day, 8, "fl_oz", clock);
        await WaterLog.AddAsync(t.Db, Profile, Day, 0.5, "l", clock);
        await WaterLog.AddAsync(t.Db, Profile, Day.AddDays(-1), 1, "cup", clock);
        await WaterLog.AddAsync(t.Db, Other, Day, 100, "ml", clock);

        var day = await WaterLog.DayAsync(t.Db, Profile, Day);
        Assert.Equal([(8.0, "fl_oz", 8 * 29.5735295625), (0.5, "l", 500.0)], day.Select(e => (e.Volume, e.VolumeUnit, e.VolumeMl)));
        // Water isn't food: the day's log stays empty.
        Assert.Empty(await FoodLog.DayAsync(t.Db, Profile, Day));

        var put = (await UploadAsync(t))[0];
        Assert.Equal(("water_entries", "PUT", glass, "2026-11-07", 8.0),
            (put.Table, put.Op, put.Id, put.Data!["local_date"]!.GetValue<string>(), put.Data["volume"]!.GetValue<double>()));

        await WaterLog.DeleteAsync(t.Db, Other, glass);
        Assert.Equal(2, (await WaterLog.DayAsync(t.Db, Profile, Day)).Count);
        await WaterLog.DeleteAsync(t.Db, Profile, glass);
        Assert.Single(await WaterLog.DayAsync(t.Db, Profile, Day));
    }

    [Theory]
    [InlineData(0, "ml")]
    [InlineData(-1, "ml")]
    [InlineData(double.NaN, "ml")]
    [InlineData(250, "l")]
    [InlineData(250, "g")]
    public async Task A_volume_the_database_would_refuse_or_that_is_no_drink_is_not_stored(double volume, string unit)
    {
        await using var t = await OpenAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => WaterLog.AddAsync(t.Db, Profile, Day, volume, unit, clock));
        Assert.Empty(await WaterLog.DayAsync(t.Db, Profile, Day));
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
