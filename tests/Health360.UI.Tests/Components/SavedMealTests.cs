using Bunit;
using Health360.LocalDb;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.UI.Tests.Components;

public sealed class SavedMealTests : AppTestContext
{
    private DateOnly Today => DateOnly.FromDateTime(App.Clock.Now.DateTime);

    private async Task<IRenderedComponent<Routes>> FoodAsync()
    {
        await SignedInAndOnboardedAsync("{}");
        var cut = Render<Routes>();
        cut.WaitForAssertion(() => cut.Find("nav.tabs"), Wait);
        Services.GetRequiredService<NavigationManager>().NavigateTo("food");
        cut.WaitForAssertion(() => cut.Find("#food-search"), Wait);
        return cut;
    }

    private async Task QuickAddAsync(IRenderedComponent<Routes> cut, string name, string energy)
    {
        await TypeAsync(cut, "#quick-name", name);
        await TypeAsync(cut, "#quick-energy", energy);
        await SubmitAsync(cut, "#quick-add");
        cut.WaitForAssertion(() => Assert.Contains(name, cut.Find("[aria-labelledby=meal-breakfast-title]").TextContent, StringComparison.Ordinal), Wait);
    }

    [Fact]
    public async Task A_logged_meal_is_saved_then_logged_on_another_day_in_another_meal_and_deleted()
    {
        var cut = await FoodAsync();
        await ChangeAsync(cut, "#food-meal", "breakfast");
        await QuickAddAsync(cut, "Toast", "200");
        await QuickAddAsync(cut, "Coffee", "5");

        await ClickAsync(cut, "#save-meal-breakfast");
        cut.WaitForAssertion(() => Assert.Equal("Breakfast", cut.Find("#saved-meal-name").GetAttribute("value")), Wait);
        await TypeAsync(cut, "#saved-meal-name", "Weekday breakfast");
        await SubmitAsync(cut, "#save-meal");
        cut.WaitForAssertion(() =>
        {
            var saved = cut.Find("#saved-meal-results").TextContent;
            Assert.Contains("Weekday breakfast", saved, StringComparison.Ordinal);
            Assert.Contains("2 items · 205 kcal", saved, StringComparison.Ordinal);
        }, Wait);
        Assert.Empty(cut.FindAll("#save-meal-form"));

        await ClickAsync(cut, "#food-next");
        cut.WaitForAssertion(() => Assert.Contains("Nothing logged", cut.Find("[aria-labelledby=food-total-title]").TextContent, StringComparison.Ordinal), Wait);
        await ChangeAsync(cut, "#food-meal", "lunch");
        await ClickAsync(cut, "button[aria-label='Log saved meal Weekday breakfast']");
        cut.WaitForAssertion(() =>
        {
            var lunch = cut.Find("[aria-labelledby=meal-lunch-title]").TextContent;
            Assert.Contains("Toast", lunch, StringComparison.Ordinal);
            Assert.Contains("Coffee", lunch, StringComparison.Ordinal);
            // Quick adds logged again from a saved meal still say so.
            Assert.Contains("Quick add", lunch, StringComparison.Ordinal);
            Assert.Contains("205 kcal", cut.Find("#food-totals").TextContent, StringComparison.Ordinal);
        }, Wait);
        // In the order the breakfast was shown when it was saved (the test clock doesn't move, so that order is the ids').
        var shown = (await FoodLog.DayAsync(App.Database.Db, ProfileId, Today)).Select(e => e.Name).ToList();
        var tomorrow = await FoodLog.DayAsync(App.Database.Db, ProfileId, Today.AddDays(1));
        Assert.Equal(shown, tomorrow.Select(e => e.Name));
        Assert.All(tomorrow, e => Assert.Equal(("lunch", SavedMeals.SavedMealEntry), (e.Meal, e.EntryMethod)));

        await ClickAsync(cut, "button[aria-label='Delete saved meal Weekday breakfast']");
        cut.WaitForAssertion(() => cut.Find("#saved-meal-results .confirm"), Wait);
        await ClickAsync(cut, "#saved-meal-results .confirm button.danger");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#saved-meal-results")), Wait);
        Assert.Empty(await SavedMeals.SearchAsync(App.Database.Db, ProfileId, null, 20));
        // The entries logged from it stay.
        Assert.Equal(2, (await FoodLog.DayAsync(App.Database.Db, ProfileId, Today.AddDays(1))).Length);
    }

    [Fact]
    public async Task A_saved_meal_is_found_by_the_food_search_and_a_blank_name_is_refused()
    {
        var cut = await FoodAsync();
        await ChangeAsync(cut, "#food-meal", "breakfast");
        await QuickAddAsync(cut, "Porridge", "300");

        await ClickAsync(cut, "#save-meal-breakfast");
        cut.WaitForAssertion(() => cut.Find("#saved-meal-name"), Wait);
        await TypeAsync(cut, "#saved-meal-name", "   ");
        await SubmitAsync(cut, "#save-meal");
        cut.WaitForAssertion(() => Assert.Contains("Give the meal a name.", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(await SavedMeals.SearchAsync(App.Database.Db, ProfileId, null, 20));

        await TypeAsync(cut, "#saved-meal-name", "Oat porridge");
        await SubmitAsync(cut, "#save-meal");
        cut.WaitForAssertion(() => cut.Find("#saved-meal-results"), Wait);

        await TypeAsync(cut, "#food-search", "toast");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#saved-meal-results")), Wait);
        await TypeAsync(cut, "#food-search", "porr");
        cut.WaitForAssertion(() => Assert.Contains("Oat porridge", cut.Find("#saved-meal-results").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("Matching saved meals", cut.Markup, StringComparison.Ordinal);
    }
}
