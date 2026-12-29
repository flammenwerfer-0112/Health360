using Bunit;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.Domain.Photos;
using Health360.LocalDb;
using Health360.UI.Data;
using Health360.UI.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.UI.Tests.Components;

/// <summary>
/// Reading a nutrition label on the Food tab, through the UI and a real local database: the <c>photo_ai</c> consent
/// first, then a framing guide, the stripped photo to check, the values to confirm with the suspect ones marked, and
/// the New food form filled in, with nothing saved until the member saves it.
/// </summary>
public sealed class LabelScanTests : AppTestContext
{
    private const string Household = "0192f0c0-0000-7000-8000-0000000000a1";

    private static readonly LabelOcrOutput Cereal = new(
        true, "Oat Crunch", "3/4 cup (30g)", 30, "g",
        new LabelOcrValues(120, 502, 3, 24, 1.5, 3, null, null, null),
        new LabelOcrValues(400, 1674, 10, 80, 5, 10, null, null, null), "g", ["Wheat"]);

    // The per-serving energy doesn't fit its macros.
    private static readonly LabelIssue EnergyMisread = new(LabelIssueKind.EnergyDoesNotMatchMacros, LabelColumn.PerServing,
        [LabelField.EnergyKcal, LabelField.Protein, LabelField.Carbohydrate, LabelField.Fat]);

    private static readonly LabelIssue ColumnsDisagree = new(LabelIssueKind.ColumnsDisagree, null, [LabelField.Fat, LabelField.ServingSize]);

    private async Task<IRenderedComponent<Routes>> FoodAsync(string unitPrefs = "{\"energy\":\"kcal\"}")
    {
        await SignedInAndOnboardedAsync(unitPrefs);
        await App.Database.Db.WriteTransaction(async tx =>
        {
            await tx.Execute("INSERT INTO households (id, name) VALUES (?, 'Home')", [Household]);
            await tx.Execute("INSERT INTO household_members (id, household_id, profile_id) VALUES ('hm', ?, ?)", [Household, ProfileId]);
            await tx.Execute("DELETE FROM ps_crud");
        });
        var cut = Render<Routes>();
        cut.WaitForAssertion(() => cut.Find("nav.tabs"), Wait);
        Services.GetRequiredService<NavigationManager>().NavigateTo("food");
        cut.WaitForAssertion(() => cut.Find("#scan-label"), Wait);
        return cut;
    }

    private Task<string> AllowAsync() =>
        Consents.RecordAsync(App.Database.Db, ProfileId, Consents.PhotoAi, LabelScanService.PhotoAiVersion, true, App.Clock);

    private async Task<IRenderedComponent<Routes>> ReadAsync(LabelReadResult answer, string unitPrefs = "{\"energy\":\"kcal\"}")
    {
        var (cut, read) = await StartReadAsync(answer, unitPrefs);
        await read;
        return cut;
    }

    // Up to tapping "Read label"; the returned task is that tap's handler, which finishes when the read does.
    private async Task<(IRenderedComponent<Routes> Cut, Task Read)> StartReadAsync(LabelReadResult answer, string unitPrefs = "{\"energy\":\"kcal\"}")
    {
        await AllowAsync();
        var cut = await FoodAsync(unitPrefs);
        App.Labels.Next = answer;
        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        await ClickAsync(cut, "#label-take");
        cut.WaitForAssertion(() => cut.Find("#label-read"), Wait);
        return (cut, ClickAsync(cut, "#label-read"));
    }

    [Fact]
    public async Task Without_consent_the_member_is_asked_first_and_not_now_sends_nothing()
    {
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#photo-ai-allow"), Wait);
        Assert.Contains("Anthropic", cut.Find("#photo-ai-body").TextContent, StringComparison.Ordinal);
        await ClickAsync(cut, "#photo-ai-decline");

        cut.WaitForAssertion(() => cut.Find("#scan-label"), Wait);
        Assert.Empty(App.Camera.Calls);
        Assert.Empty(App.Labels.Photos);
        Assert.Null(await Consents.LatestAsync(App.Database.Db, ProfileId, Consents.PhotoAi));
    }

    [Fact]
    public async Task Allowing_records_the_consent_then_the_guide_photo_and_confirm_screen_fill_new_food_without_saving_it()
    {
        var cut = await FoodAsync();
        App.Labels.Next = new LabelReadResult(LabelReadStatus.Read, Cereal, [EnergyMisread]);

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#photo-ai-allow"), Wait);
        await ClickAsync(cut, "#photo-ai-allow");

        // The decision is a new consents row, queued to upload like any change.
        cut.WaitForAssertion(() => cut.Find("#label-guide"), Wait);
        var consent = await Consents.LatestAsync(App.Database.Db, ProfileId, Consents.PhotoAi);
        Assert.Equal((1L, LabelScanService.PhotoAiVersion), (consent!.Granted, consent.Version));
        Assert.Contains("Fill the frame", cut.Find("#label-guide").TextContent, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("#label-guide svg[role=img] title"));

        await ClickAsync(cut, "#label-take");
        cut.WaitForAssertion(() => cut.Find("#label-preview img"), Wait);
        Assert.Equal(["take"], App.Camera.Calls);
        // Shown already stripped: nothing the camera wrote (here, GPS text) is on screen or sent.
        var shown = Convert.FromBase64String(cut.Find("#label-preview img").GetAttribute("src")!["data:image/jpeg;base64,".Length..]);
        Assert.True(JpegMetadata.IsStripped(shown));
        Assert.Empty(App.Labels.Photos);

        await ClickAsync(cut, "#label-read");
        cut.WaitForAssertion(() => cut.Find("#label-confirm"), Wait);
        var sent = Assert.Single(App.Labels.Photos);
        Assert.Equal(shown, sent);
        Assert.DoesNotContain("GPS", System.Text.Encoding.Latin1.GetString(sent), StringComparison.Ordinal);

        // The values as read, with the per-serving ones the checks doubt marked in text as well as style.
        Assert.Contains("Oat Crunch", cut.Find("#label-confirm-title").TextContent, StringComparison.Ordinal);
        Assert.Contains("energy doesn't match", cut.Find("#label-issues").TextContent, StringComparison.Ordinal);
        var suspect = cut.FindAll("#label-values td.suspect");
        Assert.Equal(4, suspect.Count);
        Assert.All(suspect, cell => Assert.Contains("(check)", cell.TextContent, StringComparison.Ordinal));
        Assert.Contains("Wheat", cut.Find("#label-allergens").TextContent, StringComparison.Ordinal);
        Assert.Contains("3/4 cup (30g)", cut.Find("#label-serving").TextContent, StringComparison.Ordinal);
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));

        // Per 100 g is offered first; its values have no issue, so nothing in the form is marked.
        await ClickAsync(cut, "#label-fill");
        cut.WaitForAssertion(() => Assert.Equal("Oat Crunch", Value(cut, "#new-food-name")), Wait);
        Assert.Equal(("100", "g", "400", "10", "80", "5"), (Value(cut, "#new-food-per"), Value(cut, "#new-food-basis"),
            Value(cut, "#new-food-energy"), Value(cut, "#new-food-protein"), Value(cut, "#new-food-carbohydrate"), Value(cut, "#new-food-fat")));
        Assert.Empty(cut.FindAll("#new-food-check"));
        Assert.Empty(cut.FindAll("#label-confirm"));
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));

        // Saved only now, as entered, with the label's serving as a portion.
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        var food = Assert.Single(await FoodLibrary.SearchAsync(App.Database.Db, "Oat", 5));
        Assert.Equal(("custom", "g", 400.0, 10.0, 80.0, 5.0), (food.Source, food.Basis, food.Energy100, food.Protein100, food.Carbohydrate100, food.Fat100));
        Assert.Equal("[{\"name\":\"1 serving\",\"amount\":30}]", food.Portions);
    }

    [Fact]
    public async Task The_per_serving_column_fills_its_serving_amount_and_marks_the_suspect_fields_until_edited()
    {
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, [EnergyMisread, ColumnsDisagree]));
        cut.WaitForAssertion(() => cut.Find("#label-column-per-serving"), Wait);
        Assert.Contains("per-serving and per-100", cut.Find("#label-issues").TextContent, StringComparison.Ordinal);

        await ChangeAsync(cut, "#label-column-per-serving", "on");
        await ClickAsync(cut, "#label-fill");

        cut.WaitForAssertion(() => Assert.Equal("30", Value(cut, "#new-food-per")), Wait);
        Assert.Equal(("120", "3", "24", 1.5.ToString(System.Globalization.CultureInfo.CurrentCulture)), (Value(cut, "#new-food-energy"), Value(cut, "#new-food-protein"),
            Value(cut, "#new-food-carbohydrate"), Value(cut, "#new-food-fat")));
        Assert.Contains("flagged", cut.Find("#new-food-check").TextContent, StringComparison.Ordinal);
        foreach (var id in new[] { "#new-food-per", "#new-food-energy", "#new-food-protein", "#new-food-carbohydrate", "#new-food-fat" })
        {
            Assert.Contains("suspect", cut.Find(id).GetAttribute("class") ?? "", StringComparison.Ordinal);
            Assert.Equal("new-food-check", cut.Find(id).GetAttribute("aria-describedby"));
        }

        Assert.Contains("Check the highlighted values", cut.Find("#label-note").TextContent, StringComparison.Ordinal);

        // A corrected field is the member's: no longer marked.
        await TypeAsync(cut, "#new-food-energy", "130");
        cut.WaitForAssertion(() => Assert.DoesNotContain("suspect", cut.Find("#new-food-energy").GetAttribute("class") ?? "", StringComparison.Ordinal), Wait);
        Assert.Contains("suspect", cut.Find("#new-food-fat").GetAttribute("class") ?? "", StringComparison.Ordinal);

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        var food = Assert.Single(await FoodLibrary.SearchAsync(App.Database.Db, "Oat", 5));
        Assert.Equal(130 * 100 / 30.0, food.Energy100!.Value, 9);
        Assert.Empty(cut.FindAll("#new-food-check"));
    }

    [Fact]
    public async Task In_kilojoules_the_printed_kj_is_shown_and_the_printed_kcal_saved()
    {
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []), "{\"energy\":\"kJ\"}");
        cut.WaitForAssertion(() => cut.Find("#label-fill"), Wait);
        await ClickAsync(cut, "#label-fill");

        cut.WaitForAssertion(() => Assert.Equal("1674", Value(cut, "#new-food-energy")), Wait);
        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        Assert.Equal(400.0, Assert.Single(await FoodLibrary.SearchAsync(App.Database.Db, "Oat", 5)).Energy100);
    }

    [Fact]
    public async Task A_consent_given_here_but_not_yet_on_the_server_says_so_and_keeps_the_photo()
    {
        var cut = await ReadAsync(LabelReadResult.Of(LabelReadStatus.ConsentRequired));

        cut.WaitForAssertion(() => Assert.Contains("hasn't reached the server yet", cut.Find("#label-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.NotNull(cut.Find("#label-read"));
    }

    [Theory]
    [InlineData(LabelReadStatus.NoLabel, "No nutrition label could be read")]
    [InlineData(LabelReadStatus.Refused, "couldn't be read")]
    [InlineData(LabelReadStatus.Unavailable, "isn't available right now")]
    [InlineData(LabelReadStatus.SignedOut, "needs you to be signed in")]
    [InlineData(LabelReadStatus.UnusablePhoto, "can't be read here")]
    public async Task A_read_that_fails_says_why_and_saves_nothing(LabelReadStatus status, string expected)
    {
        var cut = await ReadAsync(LabelReadResult.Of(status));

        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Find("#label-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#label-confirm"));
        Assert.Equal("", Value(cut, "#new-food-name"));
        Assert.Empty(await FoodLibrary.SearchAsync(App.Database.Db, "", 5));
    }

    [Fact]
    public async Task A_sideways_or_non_jpeg_photo_is_refused_on_the_device_and_never_sent()
    {
        await AllowAsync();
        var cut = await FoodAsync();
        App.Camera.Next = new CapturedPhoto("GIF89a"u8.ToArray(), []);

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-pick"), Wait);
        await ClickAsync(cut, "#label-pick");

        cut.WaitForAssertion(() => Assert.Contains("can't be read here", cut.Find("#label-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("#label-preview"));
        Assert.Empty(App.Labels.Photos);
    }

    [Fact]
    public async Task With_an_in_app_camera_take_photo_opens_it_and_its_photo_is_stripped_before_it_is_shown_or_sent()
    {
        await AllowAsync();
        App.LabelCamera.IsAvailable = true;
        App.Camera.CanTakePhoto = false;
        App.Labels.Next = new LabelReadResult(LabelReadStatus.Read, Cereal, []);
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        await ClickAsync(cut, "#label-take");

        cut.WaitForAssertion(() => cut.Find("#label-preview img"), Wait);
        Assert.Equal(1, App.LabelCamera.Shots);
        Assert.Empty(App.Camera.Calls);
        var shown = Convert.FromBase64String(cut.Find("#label-preview img").GetAttribute("src")!["data:image/jpeg;base64,".Length..]);
        Assert.True(JpegMetadata.IsStripped(shown));

        await ClickAsync(cut, "#label-read");
        cut.WaitForAssertion(() => cut.Find("#label-confirm"), Wait);
        Assert.Equal(shown, Assert.Single(App.Labels.Photos));
    }

    [Theory]
    [InlineData(LabelShotStatus.NoPermission, "isn't allowed to use the camera")]
    [InlineData(LabelShotStatus.NoCamera, "No camera was found")]
    public async Task An_in_app_camera_that_cannot_open_says_why_and_choosing_a_photo_still_works(LabelShotStatus status, string text)
    {
        await AllowAsync();
        App.LabelCamera.IsAvailable = true;
        App.LabelCamera.Next = new LabelShot(status, null);
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        await ClickAsync(cut, "#label-take");

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Find("#label-note").TextContent, StringComparison.Ordinal), Wait);
        Assert.NotNull(cut.Find("#label-guide"));
        Assert.Empty(App.Camera.Calls);
        await ClickAsync(cut, "#label-pick");
        cut.WaitForAssertion(() => cut.Find("#label-preview img"), Wait);
        Assert.Equal(["pick"], App.Camera.Calls);
        Assert.Empty(App.Labels.Photos);
    }

    [Fact]
    public async Task Cancelling_the_in_app_camera_stays_on_the_guide_and_sends_nothing()
    {
        await AllowAsync();
        App.LabelCamera.IsAvailable = true;
        App.LabelCamera.Next = LabelShot.Cancelled;
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        await ClickAsync(cut, "#label-take");

        cut.WaitForAssertion(() => Assert.False(cut.Find("#label-take").HasAttribute("disabled")), Wait);
        Assert.Equal(1, App.LabelCamera.Shots);
        Assert.Empty(cut.FindAll("#label-note"));
        Assert.Empty(cut.FindAll("#label-preview"));
        Assert.Empty(App.Labels.Photos);
    }

    [Fact]
    public async Task A_withdrawn_consent_asks_again_and_sends_nothing()
    {
        await AllowAsync();
        App.Clock.Now = App.Clock.Now.AddMinutes(1);
        await Consents.RecordAsync(App.Database.Db, ProfileId, Consents.PhotoAi, LabelScanService.PhotoAiVersion, false, App.Clock);
        var cut = await FoodAsync();

        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#photo-ai-allow"), Wait);

        // And the service itself won't send a photo without a grant, whatever the screen does.
        var result = await Services.GetRequiredService<LabelScanService>().ReadAsync(LabelPhoto.Prepare(Jpegs.WithGps())!, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(LabelReadStatus.ConsentRequired, result.Status);
        Assert.Empty(App.Labels.Photos);
    }

    [Fact]
    public async Task A_label_without_a_name_clears_a_name_the_app_filled_in_but_keeps_one_the_member_typed()
    {
        var unnamed = new LabelReadResult(LabelReadStatus.Read, Cereal with { ProductName = null }, []);
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []));
        cut.WaitForAssertion(() => cut.Find("#label-fill"), Wait);
        await ClickAsync(cut, "#label-fill");
        cut.WaitForAssertion(() => Assert.Equal("Oat Crunch", Value(cut, "#new-food-name")), Wait);

        // A second label, of a product whose name isn't in the photo: the first one's name goes.
        App.Labels.Next = unnamed;
        await ScanAndFillAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal("", Value(cut, "#new-food-name")), Wait);

        await TypeAsync(cut, "#new-food-name", "Granola");
        await ScanAndFillAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal("400", Value(cut, "#new-food-energy")), Wait);
        Assert.Equal("Granola", Value(cut, "#new-food-name"));

        // It stays theirs through any number of labels without a name.
        await TypeAsync(cut, "#new-food-energy", "1");
        await ScanAndFillAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal("400", Value(cut, "#new-food-energy")), Wait);
        Assert.Equal("Granola", Value(cut, "#new-food-name"));
    }

    [Fact]
    public async Task A_serving_printed_to_more_places_than_the_form_shows_is_saved_as_printed()
    {
        var precise = Cereal with { ServingSize = 30.125 };
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, precise, []));
        cut.WaitForAssertion(() => cut.Find("#label-column-per-serving"), Wait);
        await ChangeAsync(cut, "#label-column-per-serving", "on");
        await ClickAsync(cut, "#label-fill");
        cut.WaitForAssertion(() => Assert.Equal(30.13.ToString(System.Globalization.CultureInfo.CurrentCulture), Value(cut, "#new-food-per")), Wait);

        await SubmitAsync(cut, "#save-food");
        cut.WaitForAssertion(() => cut.Find("#log-food"), Wait);
        var food = Assert.Single(await FoodLibrary.SearchAsync(App.Database.Db, "Oat", 5));
        Assert.Equal(120 / 30.125 * 100, food.Energy100!.Value, 9);
    }

    private async Task ScanAndFillAsync(IRenderedComponent<Routes> cut)
    {
        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        await ClickAsync(cut, "#label-take");
        cut.WaitForAssertion(() => cut.Find("#label-read"), Wait);
        await ClickAsync(cut, "#label-read");
        cut.WaitForAssertion(() => cut.Find("#label-fill"), Wait);
        await ClickAsync(cut, "#label-fill");
    }

    [Fact]
    public async Task While_a_barcode_lookup_runs_the_reading_cannot_be_filled_in()
    {
        var lookup = new GatedSource();
        App.BarcodeSources.Add(lookup);
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []));
        cut.WaitForAssertion(() => cut.Find("#label-fill"), Wait);

        await TypeAsync(cut, "#food-barcode", "036000291452");
        var looking = SubmitAsync(cut, "#look-up-barcode");
        cut.WaitForAssertion(() => Assert.True(cut.Find("#label-fill").HasAttribute("disabled")), Wait);

        lookup.Gate.SetResult();
        await looking;
        cut.WaitForAssertion(() => Assert.False(cut.Find("#label-fill").HasAttribute("disabled")), Wait);
        await ClickAsync(cut, "#label-fill");
        cut.WaitForAssertion(() => Assert.Equal("Oat Crunch", Value(cut, "#new-food-name")), Wait);
    }

    [Fact]
    public async Task Leaving_the_tab_cancels_a_read_in_flight()
    {
        App.Labels.Gate = new TaskCompletionSource();
        var (cut, read) = await StartReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []));
        await UntilAsync(() => App.Labels.Photos.Count == 1);
        Assert.False(App.Labels.LastToken.IsCancellationRequested);

        await cut.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo("settings"));
        cut.WaitForAssertion(() => Assert.Equal("Settings", cut.Find("h1").TextContent), Wait);

        Assert.True(App.Labels.LastToken.IsCancellationRequested);
        await read;
    }

    [Fact]
    public async Task Leaving_the_tab_closes_an_open_in_app_camera_and_drops_its_photo()
    {
        await AllowAsync();
        App.LabelCamera.IsAvailable = true;
        App.LabelCamera.Gate = new TaskCompletionSource();
        var cut = await FoodAsync();
        await ClickAsync(cut, "#scan-label");
        cut.WaitForAssertion(() => cut.Find("#label-take"), Wait);
        var taking = ClickAsync(cut, "#label-take");
        await UntilAsync(() => App.LabelCamera.Shots == 1);
        Assert.False(App.LabelCamera.LastToken.IsCancellationRequested);

        await cut.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo("settings"));
        cut.WaitForAssertion(() => Assert.Equal("Settings", cut.Find("h1").TextContent), Wait);

        Assert.True(App.LabelCamera.LastToken.IsCancellationRequested);
        await taking;
        Assert.Empty(App.Labels.Photos);
    }

    [Fact]
    public async Task Cancelling_while_reading_drops_the_answer()
    {
        App.Labels.Gate = new TaskCompletionSource();
        var (cut, read) = await StartReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []));
        await UntilAsync(() => App.Labels.Photos.Count == 1);
        Assert.False(cut.Find("#label-discard").HasAttribute("disabled"));

        await ClickAsync(cut, "#label-discard");
        await read;
        cut.WaitForAssertion(() => cut.Find("#scan-label"), Wait);
        Assert.True(App.Labels.LastToken.IsCancellationRequested);
        Assert.Empty(cut.FindAll("#label-confirm"));
        Assert.Empty(cut.FindAll("#label-note"));
    }

    [Fact]
    public async Task An_open_food_facts_brand_kept_through_a_label_fill_keeps_its_attribution_until_changed()
    {
        App.BarcodeSources.Add(new FoundSource(new Health360.Contracts.Nutrition.BarcodeMatch(
            Health360.Contracts.Nutrition.BarcodeSource.OpenFoodFacts, "36000291452", "00036000291452", "Tomato soup", "Acme",
            FoodBasis.Mass, 40, 1, 7, 1, null)));
        var cut = await ReadAsync(new LabelReadResult(LabelReadStatus.Read, Cereal, []));
        cut.WaitForAssertion(() => cut.Find("#label-fill"), Wait);
        await TypeAsync(cut, "#food-barcode", "036000291452");
        await SubmitAsync(cut, "#look-up-barcode");
        cut.WaitForAssertion(() => Assert.Equal("Acme", Value(cut, "#new-food-brand")), Wait);

        // The label replaces the values but not the brand, which a label photo doesn't read: its credit stays.
        await ClickAsync(cut, "#label-fill");
        cut.WaitForAssertion(() => Assert.Equal("Oat Crunch", Value(cut, "#new-food-name")), Wait);
        Assert.Equal("Acme", Value(cut, "#new-food-brand"));
        cut.Find("#off-attribution");

        await TypeAsync(cut, "#new-food-brand", "Oaty");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#off-attribution")), Wait);
    }

    /// <summary>An online barcode source that finds one product.</summary>
    private sealed class FoundSource(Health360.Contracts.Nutrition.BarcodeMatch match) : IBarcodeOnlineSource
    {
        public Health360.Contracts.Nutrition.BarcodeSource Source => match.Source;

        public Task<BarcodeStepResult> FindAsync(string gtin, CancellationToken cancellationToken) =>
            Task.FromResult(BarcodeStepResult.Found(match));
    }

    /// <summary>An online barcode source that answers "not found" once its gate opens.</summary>
    private sealed class GatedSource : IBarcodeOnlineSource
    {
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Health360.Contracts.Nutrition.BarcodeSource Source => Health360.Contracts.Nutrition.BarcodeSource.OpenFoodFacts;

        public async Task<BarcodeStepResult> FindAsync(string gtin, CancellationToken cancellationToken)
        {
            await Gate.Task.WaitAsync(cancellationToken);
            return BarcodeStepResult.NotFound;
        }
    }

    // The reader is called after the last render, so a render-driven wait wouldn't see it: this one polls.
    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the reader.");
            await Task.Delay(20, Xunit.TestContext.Current.CancellationToken);
        }
    }

    private static string Value(IRenderedComponent<Routes> cut, string selector) => cut.Find(selector).GetAttribute("value") ?? "";
}
