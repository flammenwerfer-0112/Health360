using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.UI.Tests.Components;

/// <summary>
/// The vitamins and minerals panel on the Food tab, through a real local database (docs/calculations.md, Micronutrient
/// panel). Sam is female, born 1990-06-01, so 36 on the test clock's day (2026-10-30): females 31–50, iron RDA 18 mg,
/// calcium RDA 1,000 mg, sodium CDRR 2,300 mg.
/// </summary>
public sealed class MicronutrientPanelTests : AppTestContext
{
    private const string Today = "2026-10-30";

    /// <summary>An entry as sync brings it down, with its micronutrient snapshot as JSON.</summary>
    private Task SeedEntryAsync(string id, string localDate, string name, string nutrients) =>
        App.Database.Db.WriteTransaction(async tx =>
        {
            await tx.Execute(
                "INSERT INTO food_log_entries (id, profile_id, logged_at, local_date, meal, entry_method, name, energy, nutrients, is_estimate) " +
                "VALUES (?, ?, ?, ?, 'lunch', 'search', ?, 100, ?, 0)",
                [id, ProfileId, localDate + "T12:00:00.000Z", localDate, name, nutrients]);
            await tx.Execute("DELETE FROM ps_crud");
        });

    private async Task<IRenderedComponent<Routes>> FoodAsync(bool details = true)
    {
        await SignedInAndOnboardedAsync("{\"energy\":\"kcal\"}");
        if (details)
        {
            await App.Database.SeedDetailsAsync(ProfileId, "female", "1990-06-01", 165, "moderate");
        }

        var cut = Render<Routes>();
        cut.WaitForAssertion(() => cut.Find("nav.tabs"), Wait);
        await cut.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo("food"));
        cut.WaitForAssertion(() => cut.Find("#micronutrients"), Wait);
        return cut;
    }

    private static string Row(IRenderedComponent<Routes> cut, string code) =>
        cut.Find($"#micro-table tr[data-nutrient={code}]").TextContent;

    [Fact]
    public async Task The_day_is_compared_with_the_reference_intakes_with_unknowns_lower_bounds_and_upper_levels()
    {
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e1", Today, "Lentil soup",
            "{\"iron\":9,\"sodium\":2600,\"calcium\":500,\"magnesium\":900}");
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e2", Today, "Apple", "{\"iron\":0.5}");
        var cut = await FoodAsync();

        cut.WaitForAssertion(() => cut.Find("#micro-table"), Wait);
        // 9 + 0.5 = 9.5 mg of 18 mg = 52.8%.
        var iron = Row(cut, "iron");
        Assert.Contains("9.5 mg", iron, StringComparison.Ordinal);
        Assert.Contains("18 mg RDA", iron, StringComparison.Ordinal);
        Assert.Contains("53%", iron, StringComparison.Ordinal);
        // The apple didn't list calcium: a lower bound, not a total.
        var calcium = Row(cut, "calcium");
        Assert.Contains("at least 500 mg", calcium, StringComparison.Ordinal);
        Assert.Contains("at least 50%", calcium, StringComparison.Ordinal);
        // No entry listed vitamin K: unknown, not 0%.
        Assert.Contains("not listed", Row(cut, "vitamin_k"), StringComparison.Ordinal);
        Assert.Contains("90 µg AI", Row(cut, "vitamin_k"), StringComparison.Ordinal);

        // Sodium (and magnesium) meet their intakes. Sodium above the CDRR is flagged even as a lower bound; magnesium's UL is for supplements only, so it isn't.
        var above = cut.Find("#micro-above");
        Assert.Single(above.QuerySelectorAll("li"));
        Assert.Contains("Sodium: at least 2,600 mg, above 2,300 mg", above.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("above", Row(cut, "magnesium"), StringComparison.Ordinal);

        Assert.Equal("2 of 26 at or above the recommended intake; 22 not listed by any entry.", cut.Find("#micro-summary").TextContent);
        Assert.Contains("females 31–50", cut.Find("#micro-notes").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Seven_days_show_the_daily_average_of_the_days_with_entries()
    {
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e1", Today, "Spinach", "{\"iron\":10}");
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e2", "2026-10-27", "Beef", "{\"iron\":20}");
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e3", "2026-10-24", "Oysters", "{\"iron\":6}");
        // Outside the seven days ending today.
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e4", "2026-10-23", "Liver", "{\"iron\":100}");
        var cut = await FoodAsync();
        cut.WaitForAssertion(() => Assert.Contains("10 mg", Row(cut, "iron"), StringComparison.Ordinal), Wait);

        await ClickAsync(() => cut.FindAll("#micronutrients button[role=radio]").Single(b => b.TextContent.Contains("7 days", StringComparison.Ordinal)));

        // (10 + 20 + 6) / 3 days = 12 mg.
        cut.WaitForAssertion(() => Assert.Contains("12 mg", Row(cut, "iron"), StringComparison.Ordinal), Wait);
        Assert.Contains("67%", Row(cut, "iron"), StringComparison.Ordinal);
        Assert.Contains("Daily average of the 3 days with entries", cut.Find("#micro-days").TextContent, StringComparison.Ordinal);

        // An entry logged on another day in the range updates the average.
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e5", "2026-10-25", "Lentils", "{\"iron\":4}");
        cut.WaitForAssertion(() => Assert.Contains("10 mg", Row(cut, "iron"), StringComparison.Ordinal), Wait);
    }

    [Fact]
    public async Task Without_a_birth_date_and_sex_the_panel_asks_for_them()
    {
        await SeedEntryAsync("0192f0c0-0000-7000-8000-0000000000e1", Today, "Spinach", "{\"iron\":10}");
        var cut = await FoodAsync(details: false);

        cut.WaitForAssertion(() => Assert.Contains("Add your birth date", cut.Find("#micro-no-group").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#micro-table"));
    }
}
