using Bunit;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.Domain.Units;
using Health360.LocalDb;
using Health360.UI.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.UI.Tests.Components;

/// <summary>
/// Barcode lookup on the Food tab, through the UI and a real local database: a household food with the code is chosen
/// and logged as a barcode entry; an unknown code is handed to the new-food form, so the food is found by it next time.
/// </summary>
public sealed class BarcodeLookupTests : AppTestContext
{
    private const string Household = "0192f0c0-0000-7000-8000-0000000000a1";
    private const string Upc = "036000291452";
    private const string Ean13 = "0036000291452";

    private DateOnly Today => DateOnly.FromDateTime(App.Clock.Now.DateTime);

    private async Task<IRenderedComponent<Routes>> FoodAsync()
    {
        await SignedInAndOnboardedAsync("{\"energy\":\"kcal\"}");
        return await FoodPageAsync();
    }

    private async Task<IRenderedComponent<Routes>> FoodPageAsync()
    {
        await App.Database.Db.WriteTransaction(async tx =>
        {
            await tx.Execute("INSERT INTO households (id, name) VALUES (?, 'Home')", [Household]);
            await tx.Execute("INSERT INTO household_members (id, household_id, profile_id) VALUES ('hm', ?, ?)", [Household, ProfileId]);
            await tx.Execute("DELETE FROM ps_crud");
        });
        var cut = Render<Routes>();
        cut.WaitForAssertion(() => cut.Find("nav.tabs"), Wait);
        Services.GetRequiredService<NavigationManager>().NavigateTo("food");
        cut.WaitForAssertion(() => cut.Find("#food-barcode"), Wait);
        cut.WaitForAssertion(() => cut.Find("#new-food-name"), Wait);
        return cut;
    }

    private async Task LookUpAsync(IRenderedComponent<Routes> cut, string code)
    {
        await TypeAsync(cut, "#food-barcode", code);
        await SubmitAsync(cut, "#look-up-barcode");
    }

    [Fact]
    public async Task An_unknown_barcode_is_saved_with_the_new_food_which_is_then_found_by_it_and_logged_as_a_barcode_entry()
    {
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("None of your household's foods has this barcode.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        // With no online source, the app says so rather than claiming the code isn't listed anywhere.
        Assert.Contains("online isn't available yet", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(Upc, cut.Find("#new-food-barcode").GetAttribute("value"));

        await TypeAsync(cut, "#new-food-name", "Cereal");
        await TypeAsync(cut, "#new-food-energy", "380");
        await TypeAsync(cut, "#new-food-protein", "10");
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        Assert.Equal("", cut.Find("#new-food-barcode").GetAttribute("value"));
        await ClickAsync(cut, "#log-food-form button.secondary");

        // Scanned again, as the EAN-13 of the same product, the household's food is chosen straight away.
        await LookUpAsync(cut, Ean13);
        cut.WaitForAssertion(() => Assert.Contains("Cereal", cut.Find("#log-food-form").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#barcode-note"));
        await TypeAsync(cut, "#food-amount", "40");
        await ChangeAsync(cut, "#food-unit", "g");
        await SubmitAsync(cut, "#log-food");

        cut.WaitForAssertion(() => Assert.Contains("Cereal", cut.Find(".food-entry").TextContent, StringComparison.Ordinal), Wait);
        var entry = Assert.Single(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today));
        Assert.Equal(("barcode", 152.0), (entry.EntryMethod, entry.Energy!.Value));
        var food = Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5));
        Assert.Equal(("Cereal", Upc), (food.Name, food.Barcode));
    }

    [Fact]
    public async Task Two_household_foods_with_the_code_are_both_offered()
    {
        var cut = await FoodAsync();
        var clock = App.Clock;
        await FoodLibrary.AddAsync(App.Database.Db, Household, new FoodInput("Cola", null, FoodBasis.Volume, 100, 42, 0, 10.6, 0, []) { Barcode = Upc }, clock);
        await FoodLibrary.AddAsync(App.Database.Db, Household, new FoodInput("Cola zero", null, FoodBasis.Volume, 100, 0.3, 0, 0, 0, []) { Barcode = Ean13 }, clock);

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("#barcode-results li").Count), Wait);
        Assert.Empty(cut.FindAll("#log-food-form"));

        await ClickAsync(cut, "[aria-label='Choose Cola zero by barcode']");
        cut.WaitForAssertion(() => Assert.Contains("Cola zero", cut.Find("#log-food-form").TextContent, StringComparison.Ordinal), Wait);
        await TypeAsync(cut, "#food-amount", "330");
        await ChangeAsync(cut, "#food-unit", "ml");
        await SubmitAsync(cut, "#log-food");
        cut.WaitForAssertion(() => Assert.Contains("Cola zero", cut.Find(".food-entry").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("barcode", Assert.Single(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today)).EntryMethod);
    }

    [Fact]
    public async Task A_misread_code_is_refused_on_lookup_and_on_saving_a_food()
    {
        var cut = await FoodAsync();

        await LookUpAsync(cut, "036000291453");
        cut.WaitForAssertion(() => Assert.Contains("doesn't read right", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("", cut.Find("#new-food-barcode").GetAttribute("value"));

        await TypeAsync(cut, "#new-food-name", "Cereal");
        await TypeAsync(cut, "#new-food-energy", "380");
        await TypeAsync(cut, "#new-food-barcode", "12345");
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => Assert.Contains("barcode doesn't read right", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));
    }

    [Fact]
    public async Task An_online_source_that_cannot_answer_is_named_and_a_match_is_filled_in_but_not_saved_until_confirmed()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Unavailable };
        var usda = new FakeSource(BarcodeSource.UsdaBranded) { Answer = BarcodeStepResult.NotFound };
        App.BarcodeSources.Add(usda);
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("Open Food Facts couldn't be reached", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#off-attribution")); // no Open Food Facts data is shown
        Assert.Equal(["00036000291452"], off.Asked);
        Assert.Equal(["00036000291452"], usda.Asked);

        off.Answer = BarcodeStepResult.Found(new BarcodeMatch(
            BarcodeSource.OpenFoodFacts, "36000291452", "00036000291452", "Tomato soup", null, FoodBasis.Mass, 40, 1, 7, 1, null));
        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("Open Food Facts lists this as Tomato soup", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(Upc, cut.Find("#new-food-barcode").GetAttribute("value"));
        // Its data is shown with the attribution its licence asks for.
        var attribution = cut.Find("#off-attribution");
        Assert.Contains("Open Database License", attribution.TextContent, StringComparison.Ordinal);
        Assert.Equal(
            ["https://world.openfoodfacts.org", "https://opendatacommons.org/licenses/odbl/1-0/"],
            attribution.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));

        // A product listed without a name is still reported as listed.
        off.Answer = BarcodeStepResult.Found(new BarcodeMatch(
            BarcodeSource.OpenFoodFacts, "36000291452", "00036000291452", "", null, FoodBasis.Mass, 40, 1, 7, 1, null));
        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("Open Food Facts lists this without a name", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("add a name", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal("", cut.Find("#new-food-name").GetAttribute("value"));
        Assert.Equal(Text(40, "0.#"), cut.Find("#new-food-energy").GetAttribute("value"));

        // Nothing is saved until the form is confirmed, and a nameless food is refused like a typed one.
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("[role=alert]"), Wait);
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));
    }

    [Fact]
    public async Task An_online_match_is_saved_with_its_own_values_as_a_household_food_and_found_by_its_barcode_next_time()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("Open Food Facts lists this as Tomato soup", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains($"One serving is {Text(250, "0.##")} ml.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(
            ("Tomato soup", "Acme", Upc, "100", "ml", Text(40.1, "0.#"), "1", Text(7.25, "0.##"), Text(0.33, "0.##")),
            (Value(cut, "#new-food-name"), Value(cut, "#new-food-brand"), Value(cut, "#new-food-barcode"), Value(cut, "#new-food-per"),
                Value(cut, "#new-food-basis"), Value(cut, "#new-food-energy"), Value(cut, "#new-food-protein"),
                Value(cut, "#new-food-carbohydrate"), Value(cut, "#new-food-fat")));

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);

        // Saved as entered from a label, with the match's unrounded values rather than the rounded ones shown.
        var food = Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5));
        Assert.Equal(("custom", Household, "Tomato soup", "Acme", Upc, "ml"), (food.Source, food.HouseholdId, food.Name, food.Brand, food.Barcode, food.Basis));
        Assert.Equal(Per100(40.123456), food.Energy100);
        Assert.Equal(Per100(0.3333), food.Fat100);
        Assert.Equal("[{\"name\":\"1 serving\",\"amount\":250}]", food.Portions);

        // Found on the device from then on (the online source isn't asked again), and logged by its serving.
        await LookUpAsync(cut, Ean13);
        cut.WaitForAssertion(() => Assert.Contains("Tomato soup", cut.Find("#log-food-form").TextContent, StringComparison.Ordinal), Wait);
        Assert.Single(off.Asked);
        Assert.Equal("portion:1 serving", Value(cut, "#food-unit"));
        await TypeAsync(cut, "#food-amount", "1");
        await SubmitAsync(cut, "#log-food");
        cut.WaitForAssertion(() => Assert.Contains("Tomato soup", cut.Find(".food-entry").TextContent, StringComparison.Ordinal), Wait);
        var entry = Assert.Single(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today));
        Assert.Equal(("barcode", Per100(40.123456) * 250 / 100), (entry.EntryMethod, entry.Energy!.Value));
    }

    [Fact]
    public async Task The_serving_is_left_out_when_unticked_or_when_the_basis_is_changed()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.True(cut.Find("#new-food-serving").HasAttribute("checked")), Wait);
        await ChangeAsync(cut, "#new-food-basis", "g");
        Assert.Empty(cut.FindAll("#new-food-serving"));
        await ChangeAsync(cut, "#new-food-basis", "ml");
        await CheckAsync(cut, "#new-food-serving", false);
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        Assert.Equal("[]", Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5)).Portions);

        // A match without a serving size offers none, and its note doesn't mention one.
        off.Answer = BarcodeStepResult.Found(Soup with { Gtin = "00000096385074", ServingSize = null });
        await LookUpAsync(cut, "96385074");
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);
        Assert.Empty(cut.FindAll("#new-food-serving"));
        Assert.DoesNotContain("serving", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_kilojoules_an_unchanged_energy_keeps_the_match_value_and_an_edited_field_is_read_as_typed()
    {
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        await SignedInAndOnboardedAsync("{\"energy\":\"kJ\"}");
        var cut = await FoodPageAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal(Text(167.9, "0.#"), Value(cut, "#new-food-energy")), Wait);
        await TypeAsync(cut, "#new-food-protein", "2");
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);

        var food = Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5));
        Assert.Equal((Per100(40.123456), Per100(2)), (food.Energy100, food.Protein100));
    }

    [Fact]
    public async Task A_later_lookup_that_finds_nothing_clears_the_earlier_match_from_the_form()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);

        off.Answer = BarcodeStepResult.NotFound;
        await LookUpAsync(cut, "96385074");
        cut.WaitForAssertion(() => Assert.Contains("It isn't listed online either.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(("", "", "96385074", ""), (Value(cut, "#new-food-name"), Value(cut, "#new-food-brand"), Value(cut, "#new-food-barcode"), Value(cut, "#new-food-energy")));
    }

    [Fact]
    public async Task A_later_lookup_keeps_what_the_member_typed_and_an_invalid_code_leaves_the_form_alone()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);
        await TypeAsync(cut, "#new-food-name", "My soup");
        await TypeAsync(cut, "#new-food-protein", "2");

        // A misread code changes nothing under New food.
        await LookUpAsync(cut, "036000291453");
        cut.WaitForAssertion(() => Assert.Contains("doesn't read right", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(("My soup", "Acme", Upc, Text(40.1, "0.#")), (Value(cut, "#new-food-name"), Value(cut, "#new-food-brand"), Value(cut, "#new-food-barcode"), Value(cut, "#new-food-energy")));

        // A code found nowhere clears the earlier match's values but keeps the member's.
        off.Answer = BarcodeStepResult.NotFound;
        await LookUpAsync(cut, "96385074");
        cut.WaitForAssertion(() => Assert.Contains("the barcode is filled in", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(("My soup", "", "96385074", "", "2", "", "g"),
            (Value(cut, "#new-food-name"), Value(cut, "#new-food-brand"), Value(cut, "#new-food-barcode"), Value(cut, "#new-food-energy"),
                Value(cut, "#new-food-protein"), Value(cut, "#new-food-fat"), Value(cut, "#new-food-basis")));
        Assert.Empty(cut.FindAll("#new-food-serving"));
    }

    [Fact]
    public async Task A_match_arriving_after_the_member_typed_is_offered_rather_than_filled_in()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup), Gate = new() };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await TypeAsync(cut, "#food-barcode", Upc);
        var lookup = SubmitAsync(cut, "#look-up-barcode");
        // Asked doesn't render, so the test waits for the source itself.
        await off.Started.Task.WaitAsync(Wait, Xunit.TestContext.Current.CancellationToken);
        await TypeAsync(cut, "#new-food-name", "Soup from the shop");
        off.Gate.SetResult();
        await lookup;

        cut.WaitForAssertion(() => Assert.Contains("New food has changes of yours", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(("Soup from the shop", "", ""), (Value(cut, "#new-food-name"), Value(cut, "#new-food-energy"), Value(cut, "#new-food-barcode")));

        await ClickAsync(cut, "#fill-from-match");
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);
        Assert.Equal((Upc, Text(40.1, "0.#")), (Value(cut, "#new-food-barcode"), Value(cut, "#new-food-energy")));
        Assert.Contains("filled in under New food", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("#fill-from-match"));
    }

    [Fact]
    public async Task A_unit_change_after_the_lookup_shows_the_energy_again_in_the_new_unit_and_saves_the_match_value()
    {
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal(Text(40.1, "0.#"), Value(cut, "#new-food-energy")), Wait);
        await App.Database.Db.Execute("UPDATE profiles SET unit_prefs = '{\"energy\":\"kJ\"}' WHERE id = ?", [ProfileId]);
        cut.WaitForAssertion(() => Assert.Equal(Text(167.9, "0.#"), Value(cut, "#new-food-energy")), Wait);

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        Assert.Equal(Per100(40.123456), Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5)).Energy100);
    }

    [Fact]
    public async Task An_energy_the_member_typed_stays_theirs_across_a_unit_change_and_a_later_lookup()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal(Text(40.1, "0.#"), Value(cut, "#new-food-energy")), Wait);
        // Typed as the converted text, before the unit changes to kJ.
        var typed = Text(167.9, "0.#");
        await TypeAsync(cut, "#new-food-energy", typed);
        await App.Database.Db.Execute("UPDATE profiles SET unit_prefs = '{\"energy\":\"kJ\"}' WHERE id = ?", [ProfileId]);
        cut.WaitForAssertion(() => Assert.Contains("Energy (kJ)", cut.Find("#new-food-form").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(typed, Value(cut, "#new-food-energy"));

        off.Answer = BarcodeStepResult.NotFound;
        await LookUpAsync(cut, "96385074");
        cut.WaitForAssertion(() => Assert.Contains("It isn't listed online either.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal((typed, ""), (Value(cut, "#new-food-energy"), Value(cut, "#new-food-name")));
    }

    [Fact]
    public async Task Unticking_the_serving_is_the_member_s_choice_which_a_repeat_lookup_does_not_undo()
    {
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.True(cut.Find("#new-food-serving").HasAttribute("checked")), Wait);
        await CheckAsync(cut, "#new-food-serving", false);

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("New food has changes of yours", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.False(cut.Find("#new-food-serving").HasAttribute("checked"));
        Assert.NotEmpty(cut.FindAll("#fill-from-match"));
    }

    [Fact]
    public async Task An_unticked_serving_stops_counting_once_its_match_is_cleared()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.True(cut.Find("#new-food-serving").HasAttribute("checked")), Wait);
        await CheckAsync(cut, "#new-food-serving", false);

        // A different code found nowhere clears the match, and its serving box with it.
        off.Answer = BarcodeStepResult.NotFound;
        await LookUpAsync(cut, "96385074");
        cut.WaitForAssertion(() => Assert.Contains("It isn't listed online either.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#new-food-serving"));

        // So the next match fills the otherwise untouched form, with its serving ticked.
        off.Answer = BarcodeStepResult.Found(Soup);
        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);
        Assert.Empty(cut.FindAll("#fill-from-match"));
        Assert.True(cut.Find("#new-food-serving").HasAttribute("checked"));
    }

    [Fact]
    public async Task Retrying_the_same_code_while_the_source_is_unreachable_keeps_its_filled_in_values()
    {
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);

        off.Answer = BarcodeStepResult.Unavailable;
        await LookUpAsync(cut, Ean13);
        cut.WaitForAssertion(() => Assert.Contains("still under New food", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("Open Food Facts couldn't be reached", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(("Tomato soup", Upc, Text(40.1, "0.#")), (Value(cut, "#new-food-name"), Value(cut, "#new-food-barcode"), Value(cut, "#new-food-energy")));
        Assert.True(cut.Find("#new-food-serving").HasAttribute("checked"));
        // Open Food Facts' values are still shown, so its attribution is too.
        cut.Find("#off-attribution");

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        Assert.Empty(cut.FindAll("#off-attribution"));
        Assert.Empty(cut.FindAll("#barcode-note"));
        Assert.Equal(Per100(40.123456), Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5)).Energy100);
    }

    [Fact]
    public async Task An_energy_the_member_typed_is_saved_as_typed_after_a_unit_change()
    {
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Equal(Text(40.1, "0.#"), Value(cut, "#new-food-energy")), Wait);
        // Typed as the converted text, which the match's own energy would also show once the unit is kJ.
        await TypeAsync(cut, "#new-food-energy", Text(167.9, "0.#"));
        await App.Database.Db.Execute("UPDATE profiles SET unit_prefs = '{\"energy\":\"kJ\"}' WHERE id = ?", [ProfileId]);
        cut.WaitForAssertion(() => Assert.Contains("Energy (kJ)", cut.Find("#new-food-form").TextContent, StringComparison.Ordinal), Wait);

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        var typed = Conversion.Convert(167.9, Unit.Kilojoule, Unit.Kilocalorie);
        Assert.Equal(Per100(typed), Assert.Single(await FoodLibrary.FindByBarcodeAsync(App.Database.Db, Upc, 5)).Energy100);
    }

    [Fact]
    public async Task Without_a_camera_scanner_only_typing_the_code_is_offered()
    {
        var cut = await FoodAsync();

        Assert.Empty(cut.FindAll("#scan-barcode"));
        Assert.Equal(0, App.Scanner.Scans);
    }

    [Fact]
    public async Task A_scanned_code_is_looked_up_like_a_typed_one_and_its_household_food_logged_as_a_barcode_entry()
    {
        App.Scanner.IsAvailable = true;
        App.Scanner.Next = BarcodeScan.Scanned(Ean13);
        var cut = await FoodAsync();
        await FoodLibrary.AddAsync(App.Database.Db, Household, new FoodInput("Cereal", null, FoodBasis.Mass, 100, 380, 10, 80, 2, []) { Barcode = Upc }, App.Clock);

        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("Cereal", cut.Find("#log-food-form").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(Ean13, Value(cut, "#food-barcode"));
        await TypeAsync(cut, "#food-amount", "40");
        await ChangeAsync(cut, "#food-unit", "g");
        await SubmitAsync(cut, "#log-food");

        cut.WaitForAssertion(() => Assert.Contains("Cereal", cut.Find(".food-entry").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("barcode", Assert.Single(await FoodLog.DayAsync(App.Database.Db, ProfileId, Today)).EntryMethod);
        Assert.Equal(1, App.Scanner.Scans);
    }

    [Fact]
    public async Task A_scanned_code_found_online_fills_the_new_food_form()
    {
        App.Scanner.IsAvailable = true;
        App.Scanner.Next = BarcodeScan.Scanned(Upc);
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Equal("Tomato soup", Value(cut, "#new-food-name")), Wait);
        Assert.Equal(Upc, Value(cut, "#new-food-barcode"));
    }

    [Fact]
    public async Task A_scan_that_cannot_run_says_why_and_a_cancelled_one_changes_nothing()
    {
        App.Scanner.IsAvailable = true;
        var cut = await FoodAsync();

        App.Scanner.Next = BarcodeScan.NoPermission;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("isn't allowed to use the camera", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);

        App.Scanner.Next = BarcodeScan.NoCamera;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("No camera was found", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);

        // Cancelling changes nothing: the last line stays, and no code is filled in.
        App.Scanner.Next = BarcodeScan.Cancelled;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Equal(3, App.Scanner.Scans), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("#scan-barcode").HasAttribute("disabled")), Wait);
        Assert.Contains("No camera was found", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(("", ""), (Value(cut, "#food-barcode"), Value(cut, "#new-food-barcode")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public async Task A_cancelled_scan_leaves_the_earlier_lookup_as_it_was()
    {
        App.Scanner.IsAvailable = true;
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();

        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => Assert.Contains("filled in under New food", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);

        App.Scanner.Next = BarcodeScan.Cancelled;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Equal(1, App.Scanner.Scans), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("#scan-barcode").HasAttribute("disabled")), Wait);
        Assert.Contains("filled in under New food", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(("Tomato soup", Upc), (Value(cut, "#new-food-name"), Value(cut, "#food-barcode")));
    }

    [Fact]
    public async Task A_scan_that_cannot_run_replaces_an_earlier_offer_and_list()
    {
        App.Scanner.IsAvailable = true;
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        // A match offered behind its button, because the member had typed in New food.
        await TypeAsync(cut, "#new-food-name", "Soup");
        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => cut.Find("#fill-from-match"), Wait);

        App.Scanner.Next = BarcodeScan.NoPermission;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("isn't allowed to use the camera", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#fill-from-match"));

        // Two household foods listed for a code, then a device without a camera: the list goes too.
        await FoodLibrary.AddAsync(App.Database.Db, Household, new FoodInput("Cola", null, FoodBasis.Volume, 100, 42, 0, 10.6, 0, []) { Barcode = Ean13 }, App.Clock);
        await FoodLibrary.AddAsync(App.Database.Db, Household, new FoodInput("Cola zero", null, FoodBasis.Volume, 100, 0.3, 0, 0, 0, []) { Barcode = Ean13 }, App.Clock);
        await LookUpAsync(cut, Ean13);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("#barcode-results li").Count), Wait);
        App.Scanner.Next = BarcodeScan.NoCamera;
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("No camera was found", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#barcode-results li"));
    }

    [Fact]
    public async Task A_scan_that_fails_says_so_and_replaces_an_earlier_offer()
    {
        App.Scanner.IsAvailable = true;
        App.BarcodeSources.Add(new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) });
        var cut = await FoodAsync();
        await TypeAsync(cut, "#new-food-name", "Soup");
        await LookUpAsync(cut, Upc);
        cut.WaitForAssertion(() => cut.Find("#fill-from-match"), Wait);

        App.Scanner.Throws = new InvalidOperationException("camera");
        await ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.Contains("The camera couldn't scan", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#fill-from-match"));
        Assert.Empty(cut.FindAll("#barcode-note"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_scan_that_ends_after_the_profile_changed_is_dropped(bool backToTheFirst)
    {
        App.Scanner.IsAvailable = true;
        App.Scanner.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        App.Scanner.Next = BarcodeScan.Scanned(Upc);
        var off = new FakeSource(BarcodeSource.OpenFoodFacts) { Answer = BarcodeStepResult.Found(Soup) };
        App.BarcodeSources.Add(off);
        var cut = await FoodAsync();

        var scan = ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.True(cut.Find("#scan-barcode").HasAttribute("disabled")), Wait);

        // The signed-in user's profile is replaced while the camera is open (and, in the second case, put back).
        const string other = "0192f0c0-0000-7000-8000-000000000002";
        await ReplaceProfileAsync(ProfileId, other);
        // That profile isn't in the household, so New food says so once the tab follows it.
        cut.WaitForAssertion(() => Assert.Contains("hasn't synced", cut.Find("[aria-labelledby=new-food-title]").TextContent, StringComparison.Ordinal), Wait);
        if (backToTheFirst)
        {
            await ReplaceProfileAsync(other, ProfileId);
            cut.WaitForAssertion(() => cut.Find("#new-food-name"), Wait);
        }

        App.Scanner.Gate.SetResult();
        await scan;
        cut.WaitForAssertion(() => Assert.False(cut.Find("#scan-barcode").HasAttribute("disabled")), Wait);

        // The code read for the earlier profile isn't filled in or looked up for this one.
        Assert.Equal("", Value(cut, "#food-barcode"));
        Assert.Empty(cut.FindAll("#barcode-note"));
        Assert.Empty(off.Asked);
    }

    private Task ReplaceProfileAsync(string from, string to) => App.Database.Db.WriteTransaction(async tx =>
    {
        await tx.Execute("DELETE FROM profiles WHERE id = ?", [from]);
        await tx.Execute(
            "INSERT INTO profiles (id, user_id, display_name, unit_prefs, onboarded_at, timezone, currency) VALUES (?, ?, 'Alex', '{\"energy\":\"kcal\"}', '2026-10-29T08:00:00.000Z', 'UTC', 'USD')",
            [to, App.Auth.UserId]);
    });

    [Fact]
    public async Task While_the_camera_is_open_the_scan_and_look_up_buttons_wait()
    {
        App.Scanner.IsAvailable = true;
        App.Scanner.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        App.Scanner.Next = BarcodeScan.Scanned(Upc);
        var cut = await FoodAsync();

        var scan = ClickAsync(cut, "#scan-barcode");
        cut.WaitForAssertion(() => Assert.True(cut.Find("#scan-barcode").HasAttribute("disabled")), Wait);
        Assert.True(cut.Find("#look-up-barcode").HasAttribute("disabled"));

        App.Scanner.Gate.SetResult();
        await scan;
        cut.WaitForAssertion(() => Assert.Contains("None of your household's foods has this barcode.", cut.Find("#barcode-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.False(cut.Find("#scan-barcode").HasAttribute("disabled"));
    }

    private static readonly BarcodeMatch Soup = new(
        BarcodeSource.OpenFoodFacts, "36000291452", "00036000291452", "Tomato soup", "Acme", FoodBasis.Volume, 40.123456, 1, 7.25, 0.3333, 250);

    private static string Value(IRenderedComponent<Routes> cut, string selector) => cut.Find(selector).GetAttribute("value") ?? "";

    private static string Text(double value, string format) => value.ToString(format, System.Globalization.CultureInfo.CurrentCulture);

    // How a value entered for 100 g or ml is stored (FoodInput.Per100 with an amount of 100).
    private static double Per100(double value) => value * 100 / 100;

    private sealed class FakeSource(BarcodeSource source) : IBarcodeOnlineSource
    {
        public BarcodeSource Source => source;

        public BarcodeStepResult Answer { get; set; } = BarcodeStepResult.NotFound;

        public List<string> Asked { get; } = [];

        /// <summary>When set, the answer waits until it completes, like a slow network.</summary>
        public TaskCompletionSource? Gate { get; init; }

        /// <summary>Completes when the source is first asked.</summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<BarcodeStepResult> FindAsync(string gtin, CancellationToken cancellationToken)
        {
            Asked.Add(gtin);
            Started.TrySetResult();
            if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
            return Answer;
        }
    }
}
