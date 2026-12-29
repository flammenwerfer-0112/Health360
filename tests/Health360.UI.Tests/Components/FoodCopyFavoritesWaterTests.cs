using Bunit;
using Health360.LocalDb;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.UI.Tests.Components;

/// <summary>Copying a meal or day, favorites and the water card on the Food tab.</summary>
public sealed class FoodCopyFavoritesWaterTests : AppTestContext
{
    private const string Household = "0192f0c0-0000-7000-8000-0000000000a1";
    private const string Bread = "0192f0c0-0000-7000-8000-0000000000f1";
    private const string Porridge = "0192f0c0-0000-7000-8000-0000000000e1";

    private DateOnly Today => DateOnly.FromDateTime(App.Clock.Now.DateTime);

    private async Task<IRenderedComponent<Routes>> FoodAsync(string unitPrefs = "{}")
    {
        await SignedInAndOnboardedAsync(unitPrefs);
        await App.Database.Db.WriteTransaction(async tx =>
        {
            await tx.Execute("INSERT INTO households (id, name) VALUES (?, 'Home')", [Household]);
            await tx.Execute("INSERT INTO household_members (id, household_id, profile_id) VALUES ('hm', ?, ?)", [Household, ProfileId]);
            await tx.Execute("INSERT INTO foods (id, household_id, source, name, basis, energy_100, nutrients_100, portions) VALUES (?, ?, 'custom', 'Bread', 'g', 250, '{}', '[]')", [Bread, Household]);
            await tx.Execute("INSERT INTO recipes (id, household_id, name, servings) VALUES (?, ?, 'Porridge', 2)", [Porridge, Household]);
            await tx.Execute("DELETE FROM ps_crud");
        });
        var cut = Render<Routes>();
        cut.WaitForAssertion(() => cut.Find("nav.tabs"), Wait);
        Services.GetRequiredService<NavigationManager>().NavigateTo("food");
        cut.WaitForAssertion(() => cut.Find("#recipe-results"), Wait);
        return cut;
    }

    private async Task QuickAddAsync(IRenderedComponent<Routes> cut, string meal, string name, string energy)
    {
        await ChangeAsync(cut, "#food-meal", meal);
        await TypeAsync(cut, "#quick-name", name);
        await TypeAsync(cut, "#quick-energy", energy);
        await SubmitAsync(cut, "#quick-add");
        cut.WaitForAssertion(() => Assert.Contains(name, cut.Find($"[aria-labelledby=meal-{meal}-title]").TextContent, StringComparison.Ordinal), Wait);
    }

    [Fact]
    public async Task Yesterdays_meal_is_copied_to_today_in_another_meal()
    {
        var cut = await FoodAsync();
        await ClickAsync(cut, "#food-previous");
        cut.WaitForAssertion(() => cut.Find("#food-today"), Wait);
        await QuickAddAsync(cut, "breakfast", "Toast", "200");
        await QuickAddAsync(cut, "dinner", "Pizza", "800");

        await ClickAsync(cut, "#copy-meal-dinner");
        // Looking at another day, today is offered.
        cut.WaitForAssertion(() => Assert.Equal(Today.ToString("yyyy-MM-dd", null), cut.Find("#copy-date").GetAttribute("value")), Wait);
        await ChangeAsync(cut, "#copy-meal", "lunch");
        await SubmitAsync(cut, "#copy");
        cut.WaitForAssertion(() => Assert.Contains("Copied 1 entry to lunch on", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#copy-form"));

        await ClickAsync(cut, "#food-today");
        cut.WaitForAssertion(() =>
        {
            var lunch = cut.Find("[aria-labelledby=meal-lunch-title]").TextContent;
            Assert.Contains("Pizza", lunch, StringComparison.Ordinal);
            Assert.Contains("Quick add", lunch, StringComparison.Ordinal);
        }, Wait);
        Assert.Single(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today));
    }

    [Fact]
    public async Task A_day_is_copied_with_each_meal_and_not_onto_itself()
    {
        var cut = await FoodAsync();
        await QuickAddAsync(cut, "breakfast", "Toast", "200");
        await QuickAddAsync(cut, "dinner", "Pizza", "800");

        await ClickAsync(cut, "#copy-day");
        var tomorrow = Today.AddDays(1).ToString("yyyy-MM-dd", null);
        cut.WaitForAssertion(() => Assert.Equal(tomorrow, cut.Find("#copy-date").GetAttribute("value")), Wait);
        await TypeAsync(cut, "#copy-date", Today.ToString("yyyy-MM-dd", null));
        await SubmitAsync(cut, "#copy");
        cut.WaitForAssertion(() => Assert.Contains("Choose another day", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);

        await TypeAsync(cut, "#copy-date", tomorrow);
        await SubmitAsync(cut, "#copy");
        cut.WaitForAssertion(() => Assert.Contains("Copied 2 entries to", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Equal([("breakfast", "Toast"), ("dinner", "Pizza")],
            (await FoodLog.DayAsync(App.Database.Db, ProfileId, Today.AddDays(1))).Select(e => (e.Meal, e.Name)).Order());
        Assert.Equal(2, (await FoodLog.DayAsync(App.Database.Db, ProfileId, Today)).Count);
    }

    [Fact]
    public async Task A_food_and_a_recipe_are_marked_listed_first_and_unmarked()
    {
        var cut = await FoodAsync();
        Assert.Empty(cut.FindAll("#favorite-results"));
        await ClickAsync(cut, "button[aria-label='Add Porridge to favorites']");
        // Listed once: under Favorites, not also under the recipes.
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Porridge", cut.Find("#favorite-results").TextContent, StringComparison.Ordinal);
            Assert.Empty(cut.FindAll("#recipe-results"));
        }, Wait);

        await TypeAsync(cut, "#food-search", "bread");
        cut.WaitForAssertion(() => cut.Find("button[aria-label='Add Bread to favorites']"), Wait);
        Assert.Empty(cut.FindAll("#favorite-results"));
        await ClickAsync(cut, "button[aria-label='Add Bread to favorites']");
        cut.WaitForAssertion(() => cut.Find("#food-results button[aria-label='Remove Bread from favorites']"), Wait);

        await TypeAsync(cut, "#food-search", "");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("#favorite-results li").Count), Wait);
        await ClickAsync(cut, "#favorite-results button[aria-label='Choose Bread']");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);

        await ClickAsync(cut, "button[aria-label='Remove Porridge from favorites']");
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Porridge", cut.Find("#favorite-results").TextContent, StringComparison.Ordinal);
            Assert.Contains("Porridge", cut.Find("#recipe-results").TextContent, StringComparison.Ordinal);
        }, Wait);
    }

    [Fact]
    public async Task A_day_is_copied_with_its_water_even_when_it_has_no_food()
    {
        var cut = await FoodAsync("{\"volume\":\"ml\"}");
        Assert.Empty(cut.FindAll("#copy-day"));
        await ClickAsync(cut, "[data-water='250']");
        cut.WaitForAssertion(() => cut.Find("#copy-day"), Wait);
        await ClickAsync(cut, "#copy-day");
        await SubmitAsync(cut, "#copy");
        cut.WaitForAssertion(() => Assert.Contains("Copied 1 drink of water to", cut.Markup, StringComparison.Ordinal), Wait);

        await QuickAddAsync(cut, "breakfast", "Toast", "200");
        await ClickAsync(cut, "#copy-day");
        cut.WaitForAssertion(() => Assert.Contains("Copy 1 entry and 1 drink of water to", cut.Find("#copy-form").TextContent, StringComparison.Ordinal), Wait);
        await SubmitAsync(cut, "#copy");
        cut.WaitForAssertion(() => Assert.Contains("Copied 1 entry and 1 drink of water to", cut.Markup, StringComparison.Ordinal), Wait);

        await ClickAsync(cut, "#food-next");
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("500 ml", cut.Find("#water-total").TextContent);
            Assert.Contains("Toast", cut.Find("[aria-labelledby=meal-breakfast-title]").TextContent, StringComparison.Ordinal);
        }, Wait);
    }

    [Fact]
    public async Task A_saved_meal_is_marked_listed_with_the_favorites_and_logged_from_there()
    {
        var cut = await FoodAsync();
        await QuickAddAsync(cut, "breakfast", "Toast", "200");
        await ClickAsync(cut, "#save-meal-breakfast");
        await SubmitAsync(cut, "#save-meal");
        cut.WaitForAssertion(() => cut.Find("#saved-meal-results"), Wait);

        await ClickAsync(cut, "button[aria-label='Add saved meal Breakfast to favorites']");
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("1 item · 200 kcal", cut.Find("#favorite-results").TextContent, StringComparison.Ordinal);
            Assert.Empty(cut.FindAll("#saved-meal-results"));
        }, Wait);
        await ClickAsync(cut, "#favorite-results button[aria-label='Log saved meal Breakfast']");
        cut.WaitForAssertion(() => Assert.Contains("Logged Breakfast in", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Equal(2, (await FoodLog.DayAsync(App.Database.Db, ProfileId, Today)).Count);

        await ClickAsync(cut, "button[aria-label='Remove saved meal Breakfast from favorites']");
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("#favorite-results"));
            cut.Find("#saved-meal-results");
        }, Wait);
    }

    [Fact]
    public async Task A_daily_water_target_is_set_compared_changed_and_removed()
    {
        var cut = await FoodAsync("{\"volume\":\"fl_oz\"}");
        cut.WaitForAssertion(() => Assert.Equal("Set a daily target", cut.Find("#set-water-target").TextContent), Wait);
        await ClickAsync(cut, "#set-water-target");
        await SubmitAsync(cut, "#save-water-target");
        cut.WaitForAssertion(() => Assert.Contains("Enter the target as a number.", cut.Find("#water [role=alert]").TextContent, StringComparison.Ordinal), Wait);
        await TypeAsync(cut, "#water-target-amount", "24");
        await SubmitAsync(cut, "#save-water-target");
        cut.WaitForAssertion(() => Assert.Equal("0 fl oz of 24 fl oz · 24 fl oz left", cut.Find("#water-total").TextContent), Wait);
        Assert.Empty(cut.FindAll("#water-target-form"));

        await ClickAsync(cut, "[data-water='8']");
        cut.WaitForAssertion(() => Assert.Equal("8 fl oz of 24 fl oz · 16 fl oz left", cut.Find("#water-total").TextContent), Wait);
        await ClickAsync(cut, "[data-water='16']");
        cut.WaitForAssertion(() => Assert.Equal("24 fl oz of 24 fl oz · target reached", cut.Find("#water-total").TextContent), Wait);

        // The form opens on the target as entered; another day is compared with the same one, and says so.
        await ClickAsync(cut, "#set-water-target");
        cut.WaitForAssertion(() => Assert.Equal("24", cut.Find("#water-target-amount").GetAttribute("value")), Wait);
        await ChangeAsync(cut, "#water-target-unit", "l");
        await TypeAsync(cut, "#water-target-amount", "2");
        await SubmitAsync(cut, "#save-water-target");
        cut.WaitForAssertion(() => Assert.Contains("of 67.6 fl oz", cut.Find("#water-total").TextContent, StringComparison.Ordinal), Wait);
        await ClickAsync(cut, "#food-previous");
        cut.WaitForAssertion(() => Assert.Contains("0 fl oz of 67.6 fl oz", cut.Find("#water-total").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("Compared with your current target.", cut.Find("#water").TextContent, StringComparison.Ordinal);

        await ClickAsync(cut, "#set-water-target");
        await ClickAsync(cut, "#remove-water-target");
        cut.WaitForAssertion(() => Assert.Contains("None logged", cut.Find("#water-total").TextContent, StringComparison.Ordinal), Wait);
        Assert.Null(await WaterTargetStore.GetAsync(App.Database.Db, ProfileId));
    }

    [Fact]
    public async Task A_favorite_synced_from_another_device_appears()
    {
        var cut = await FoodAsync();
        await FoodFavorites.SetFoodAsync(App.Database.Db, ProfileId, Bread, true, App.Clock);
        cut.WaitForAssertion(() => Assert.Contains("Bread", cut.Find("#favorite-results").TextContent, StringComparison.Ordinal), Wait);
    }

    [Fact]
    public async Task Water_is_added_by_a_tap_or_typed_totalled_for_the_day_and_deleted()
    {
        var cut = await FoodAsync("{\"volume\":\"ml\"}");
        cut.WaitForAssertion(() => Assert.Contains("None logged", cut.Find("#water-total").TextContent, StringComparison.Ordinal), Wait);
        await ClickAsync(cut, "[data-water='250']");
        cut.WaitForAssertion(() => Assert.Equal("250 ml", cut.Find("#water-total").TextContent), Wait);
        await TypeAsync(cut, "#water-amount", "1.2505");
        await ChangeAsync(cut, "#water-unit", "l");
        await SubmitAsync(cut, "#add-water");
        cut.WaitForAssertion(() => Assert.Equal("1,501 ml", cut.Find("#water-total").TextContent), Wait);
        // Each entry stays as entered.
        Assert.Contains("1.2505 L", cut.Find("#water-entries").TextContent, StringComparison.Ordinal);

        await SubmitAsync(cut, "#add-water");
        cut.WaitForAssertion(() => Assert.Contains("Enter the amount as a number.", cut.Find("#water [role=alert]").TextContent, StringComparison.Ordinal), Wait);

        await ClickAsync(cut, "button[aria-label='Delete 250 ml of water']");
        cut.WaitForAssertion(() => cut.Find("#water .confirm"), Wait);
        await ClickAsync(cut, "#water .confirm button.danger");
        cut.WaitForAssertion(() => Assert.Equal("1,251 ml", cut.Find("#water-total").TextContent), Wait);

        await ClickAsync(cut, "#food-previous");
        cut.WaitForAssertion(() => Assert.Contains("None logged", cut.Find("#water-total").TextContent, StringComparison.Ordinal), Wait);
        // Water isn't a log entry: the day's food stays empty.
        Assert.Empty(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today));
    }

    [Fact]
    public async Task Water_is_offered_and_totalled_in_the_preferred_unit()
    {
        var cut = await FoodAsync("{\"volume\":\"fl_oz\"}");
        await ClickAsync(cut, "[data-water='8']");
        await WaterLog.AddAsync(App.Database.Db, ProfileId, Today, 500, "ml", App.Clock);
        cut.WaitForAssertion(() => Assert.Equal("24.9 fl oz", cut.Find("#water-total").TextContent), Wait);
        Assert.Equal("fl_oz", cut.Find("#water-unit").GetAttribute("value"));
    }

    [Fact]
    public async Task Another_profile_sees_none_of_the_first_ones_favorites_or_water()
    {
        var cut = await FoodAsync("{\"volume\":\"ml\"}");
        await ClickAsync(cut, "button[aria-label='Add Porridge to favorites']");
        cut.WaitForAssertion(() => cut.Find("#favorite-results"), Wait);
        await ClickAsync(cut, "[data-water='250']");
        cut.WaitForAssertion(() => Assert.Equal("250 ml", cut.Find("#water-total").TextContent), Wait);

        await App.Database.Db.WriteTransaction(async tx =>
        {
            await tx.Execute("DELETE FROM profiles WHERE id = ?", [ProfileId]);
            await tx.Execute(
                "INSERT INTO profiles (id, user_id, display_name, unit_prefs, onboarded_at, timezone, currency) VALUES (?, ?, 'Alex', '{\"volume\":\"ml\"}', '2026-10-29T08:00:00.000Z', 'UTC', 'USD')",
                ["0192f0c0-0000-7000-8000-000000000002", App.Auth.UserId]);
        });
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("None logged", cut.Find("#water-total").TextContent, StringComparison.Ordinal);
            Assert.Empty(cut.FindAll("#favorite-results"));
        }, Wait);
    }
}
