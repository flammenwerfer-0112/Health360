using System.Text.Json;
using Health360.Contracts.Ai;
using Health360.Domain.Photos;
using Health360.Evals.LabelOcr;
using Health360.Server.Ai;

namespace Health360.Evals.Tests;

/// <summary>The offline commands end to end in a scratch eval set: add, check, draft and score. No API calls.</summary>
public sealed class CommandTests : IDisposable
{
    private readonly TempDir set = new();
    private readonly TempDir inbox = new();
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();

    public CommandTests()
    {
        File.WriteAllText(Path.Combine(set.Path, "manifest.json"), """{"version":1,"cases":[]}""");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Manifest => Path.Combine(set.Path, "manifest.json");

    public void Dispose()
    {
        set.Dispose();
        inbox.Dispose();
        output.Dispose();
        error.Dispose();
    }

    private Task<int> Run(params string[] args) => LabelOcrCommand.RunAsync([.. args, "--dir", set.Path], output, error, Ct);

    [Fact]
    public async Task Add_strips_each_photo_and_adds_it_unverified()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "Oat Crunch (front).JPG"), TestJpegs.WithGps());
        File.WriteAllBytes(Path.Combine(inbox.Path, "sideways.jpg"), TestJpegs.WithGps(orientation: 6));
        File.WriteAllText(Path.Combine(inbox.Path, "notes.txt"), "not a photo");

        var exit = await Run("add", inbox.Path, "--format", "us", "--conditions", "glare,curved");

        Assert.Equal(1, exit); // The sideways photo is refused.
        Assert.Contains("sideways", error.ToString(), StringComparison.Ordinal);
        var added = Assert.Single(EvalSet.Load(Manifest).Cases);
        Assert.Equal("oat-crunch-front", added.Id);
        Assert.False(added.Verified);
        Assert.Equal(["glare", "curved"], added.Conditions);
        var photo = File.ReadAllBytes(Path.Combine(set.Path, added.Photo));
        Assert.True(JpegMetadata.IsStripped(photo));
        Assert.Equal(EvalPhotos.Sha256(photo), added.Sha256);
        Assert.Equal(0, await Run("check"));
    }

    [Fact]
    public async Task Every_command_refuses_a_manifest_with_a_null_case_instead_of_crashing()
    {
        File.WriteAllText(Manifest, """{"version":1,"cases":[null]}""");

        Assert.Equal(2, await Run("check"));
        Assert.Equal(2, await Run("add", inbox.Path));
        Assert.Contains("null entry", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Add_does_not_write_over_a_file_the_manifest_does_not_list()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "oats.jpg"), TestJpegs.WithGps());
        Directory.CreateDirectory(Path.Combine(set.Path, "photos"));
        File.WriteAllText(Path.Combine(set.Path, "photos", "oats.jpg"), "someone else's file");

        Assert.Equal(1, await Run("add", inbox.Path));
        Assert.Contains("isn't in the manifest", error.ToString(), StringComparison.Ordinal);
        Assert.Equal("someone else's file", File.ReadAllText(Path.Combine(set.Path, "photos", "oats.jpg")));
        Assert.Empty(EvalSet.Load(Manifest).Cases);
    }

    [Fact]
    public async Task Adding_a_listed_photo_again_restores_it_when_missing_and_refuses_when_changed()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "oats.jpg"), TestJpegs.WithGps());
        Assert.Equal(0, await Run("add", inbox.Path));
        var photo = Path.Combine(set.Path, "photos", "oats.jpg");

        File.Delete(photo);
        Assert.Equal(0, await Run("add", inbox.Path));
        Assert.Equal(0, await Run("check"));

        File.WriteAllText(photo, "changed");
        Assert.Equal(1, await Run("add", inbox.Path));
        Assert.Contains("no longer matches", error.ToString(), StringComparison.Ordinal);
        Assert.Equal("changed", File.ReadAllText(photo));

        // A folder where the photo should be is refused, not a crash.
        File.Delete(photo);
        Directory.CreateDirectory(photo);
        Assert.Equal(1, await Run("add", inbox.Path));
    }

    [Fact]
    public async Task Check_requires_fifty_verified_photos_for_the_exit_criterion()
    {
        Assert.Equal(0, await Run("check"));
        Assert.Equal(1, await Run("check", "--require-exit"));
    }

    [Fact]
    public async Task Draft_fills_unverified_cases_from_a_run_and_score_reports_against_the_manifest()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "cereal.jpg"), TestJpegs.Plain());
        await Run("add", inbox.Path);
        var added = Assert.Single(EvalSet.Load(Manifest).Cases);

        var results = await EvalRunner.RunAsync(
            [added],
            c => File.ReadAllBytes(Path.Combine(set.Path, c.Photo)),
            (_, _) => Task.FromResult(Reading(Labels.Cereal(servingKcal: 210))),
            concurrency: 2,
            "claude-opus-5-5",
            TimeProvider.System,
            null,
            Ct);
        var resultsPath = Path.Combine(set.Path, "results.json");
        File.WriteAllText(resultsPath, JsonSerializer.Serialize(results, EvalSet.Json));

        Assert.Equal(0, await Run("draft", resultsPath));
        var drafted = Assert.Single(EvalSet.Load(Manifest).Cases);
        Assert.False(drafted.Verified);
        Assert.Equal(210, drafted.Expected!.PerServing!.EnergyKcal);

        // The person corrects the misread value against the label and marks it verified.
        EvalSet.Save(Manifest, new EvalManifest(1, [drafted with { Verified = true, Expected = Labels.Cereal() }]));
        var summaryPath = Path.Combine(set.Path, "summary.md");

        Assert.Equal(0, await Run("score", resultsPath, "--summary", summaryPath));
        Assert.Equal(1, await Run("score", resultsPath, "--require-exit"));
        var report = File.ReadAllText(summaryPath);
        Assert.Contains("| **energyKcal** | 50.0% | 2 | 1 | 0 | 0 |", report, StringComparison.Ordinal);
        Assert.Contains("| cereal | PerServing | energyKcal | 120 | 210 | Wrong | yes |", report, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.ChangeExtension(resultsPath, ".md")));
    }

    [Fact]
    public async Task Score_fails_on_a_regression_against_the_baseline()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "cereal.jpg"), TestJpegs.Plain());
        await Run("add", inbox.Path);
        var added = Assert.Single(EvalSet.Load(Manifest).Cases);
        EvalSet.Save(Manifest, new EvalManifest(1, [added with { Verified = true, Expected = Labels.Cereal() }]));
        var baseline = Write("baseline.json", added, Labels.Cereal());
        var worse = Write("worse.json", added, Labels.Cereal(servingKcal: 210));

        Assert.Equal(0, await Run("score", baseline, "--baseline", baseline));
        Assert.Equal(1, await Run("score", worse, "--baseline", baseline));
        Assert.Contains("energyKcal: 50.0% exact, down from 100.0%.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calls_that_never_reached_the_model_fail_the_run()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "cereal.jpg"), TestJpegs.Plain());
        await Run("add", inbox.Path);
        var added = Assert.Single(EvalSet.Load(Manifest).Cases);
        EvalSet.Save(Manifest, new EvalManifest(1, [added with { Verified = true, Expected = Labels.Cereal() }]));
        var failed = Path.Combine(set.Path, "failed.json");
        var results = new EvalResults(1, DateTimeOffset.UnixEpoch, null, [Labels.Result(added.Id, null, outcome: "UpstreamError", sha: added.Sha256)]);
        File.WriteAllText(failed, JsonSerializer.Serialize(results, EvalSet.Json));

        Assert.Equal(1, await Run("score", failed));
        Assert.Contains("didn't reach the model", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_without_verified_photos_calls_nothing_and_fails()
    {
        Assert.Equal(1, await Run("run"));
        Assert.Contains("No photos to run", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_commands_and_bad_options_are_usage_errors()
    {
        Assert.Equal(2, await Run("frobnicate"));
        Assert.Equal(2, await Run("run", "--concurrency", "0"));
        Assert.Equal(2, await Run("add"));
        Assert.Equal(2, await LabelOcrCommand.RunAsync(["check", "--dir"], output, error, Ct));
        Assert.Equal(2, await Run("score", "results.json", "--require-exiit"));
        Assert.Equal(2, await Run("add", inbox.Path, "--conditions", "sunny"));
        Assert.Empty(EvalSet.Load(Manifest).Cases);
    }

    [Fact]
    public async Task Add_refuses_a_file_name_with_nothing_to_make_an_id_from()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "___.jpg"), TestJpegs.Plain());

        Assert.Equal(1, await Run("add", inbox.Path));
        Assert.Empty(EvalSet.Load(Manifest).Cases);
        Assert.Contains("Rename the file", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_baseline_sharing_no_photos_with_the_run_fails_the_comparison()
    {
        File.WriteAllBytes(Path.Combine(inbox.Path, "cereal.jpg"), TestJpegs.Plain());
        await Run("add", inbox.Path);
        var added = Assert.Single(EvalSet.Load(Manifest).Cases);
        EvalSet.Save(Manifest, new EvalManifest(1, [added with { Verified = true, Expected = Labels.Cereal() }]));
        var run = Write("run.json", added, Labels.Cereal());
        var stale = Write("stale.json", added with { Sha256 = new string('b', 64) }, Labels.Cereal());

        Assert.Equal(1, await Run("score", run, "--baseline", stale));
        Assert.Contains("shares no scored photos", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Oat Crunch (front)", "oat-crunch-front")]
    [InlineData("IMG_2041", "img-2041")]
    [InlineData("--weird__", "weird")]
    public void Ids_come_from_file_names(string name, string id) => Assert.Equal(id, LabelOcrCommand.IdFrom(name));

    private string Write(string name, EvalCase c, LabelOcrOutput reading)
    {
        var path = Path.Combine(set.Path, name);
        var results = new EvalResults(1, DateTimeOffset.UnixEpoch, "claude-opus-5-5", [Labels.Result(c.Id, reading, sha: c.Sha256)]);
        File.WriteAllText(path, JsonSerializer.Serialize(results, EvalSet.Json));
        return path;
    }

    private static LabelOcrResult Reading(LabelOcrOutput output)
    {
        var usage = new AiUsage(1000, 200);
        var issues = Health360.Domain.Nutrition.LabelChecks.Check(output.ToReading());
        return new LabelOcrResult(ClaudeOutcome.Ok, new LabelOcrResponse(output, issues, "claude-opus-5-5", usage), "claude-opus-5-5", usage);
    }
}
