using Health360.Domain.Photos;
using Health360.Evals.LabelOcr;
using Health360.UI.Data;

namespace Health360.Evals.Tests;

public sealed class EvalSetTests
{
    [Fact]
    public void A_well_formed_case_has_no_problems()
    {
        Assert.Empty(EvalSet.Problems(new EvalManifest(1, [Labels.Case("oat-crunch", Labels.Cereal())]), folder: null));
    }

    [Fact]
    public void Bad_ids_paths_hashes_formats_and_conditions_are_reported()
    {
        var bad = new EvalCase("Oat Crunch", "photos/other.jpg", "ABC", "fr", ["foggy"]);

        var problems = EvalSet.Problems(new EvalManifest(2, [bad, bad]), folder: null);

        Assert.Contains(problems, p => p.StartsWith("version", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("lowercase letters", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("used twice", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("photo must be", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("sha256", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("format must be", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("unknown condition 'foggy'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_verified_case_needs_expected_values_that_pass_the_output_validator()
    {
        var noUnit = Labels.Cereal() with { ServingSizeUnit = null };

        var problems = EvalSet.Problems(
            new EvalManifest(1, [Labels.Case("empty", null), Labels.Case("no-unit", noUnit)]),
            folder: null);

        Assert.Contains(problems, p => p.StartsWith("case 'empty': a verified case needs", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("case 'no-unit': expected.ServingSizeUnit", StringComparison.Ordinal));
    }

    [Fact]
    public void A_misspelt_or_missing_property_in_the_manifest_is_an_error_not_a_null()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "manifest.json");
        File.WriteAllText(path, """
            {"version":1,"cases":[{"id":"a","photo":"photos/a.jpg","sha256":"x","expected":{
              "readable":true,"productName":null,"servingSizeText":null,"servingSize":null,"servingSizeUnit":null,
              "perServing":{"energyKcal":120,"energyKj":null,"protien":3,"carbohydrate":24,"fat":1,"fiber":null,
                "sugarAlcohols":null,"alcohol":null,"organicAcids":null},
              "per100":null,"per100Unit":null,"allergens":[]}}]}
            """);

        var error = Assert.Throws<EvalSetException>(() => EvalSet.Load(path));
        Assert.Contains("protien", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Photos_must_be_present_match_their_hash_and_carry_no_metadata()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "photos"));
        var withGps = TestJpegs.WithGps();
        File.WriteAllBytes(Path.Combine(dir.Path, "photos", "gps.jpg"), withGps);
        File.WriteAllBytes(Path.Combine(dir.Path, "photos", "changed.jpg"), TestJpegs.Plain());
        var manifest = new EvalManifest(1,
        [
            Labels.Case("gps", Labels.Cereal(), sha: EvalPhotos.Sha256(withGps)),
            Labels.Case("changed", Labels.Cereal(), sha: EvalPhotos.Sha256(TestJpegs.Plain(seed: 0x99))),
            Labels.Case("missing", Labels.Cereal()),
        ]);

        var problems = EvalSet.Problems(manifest, dir.Path);

        Assert.Contains(problems, p => p.StartsWith("case 'gps'", StringComparison.Ordinal) && p.Contains("metadata", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("case 'changed'", StringComparison.Ordinal) && p.Contains("sha256", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("case 'missing'", StringComparison.Ordinal) && p.Contains("missing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_null_case_is_refused_and_a_photo_missing_from_the_manifest_is_reported()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "photos"));
        File.WriteAllBytes(Path.Combine(dir.Path, "photos", "stray.jpg"), TestJpegs.WithGps());
        File.WriteAllText(Path.Combine(dir.Path, "photos", ".gitkeep"), "");
        Directory.CreateDirectory(Path.Combine(dir.Path, "photos", "nested"));
        File.WriteAllBytes(Path.Combine(dir.Path, "photos", "nested", "deep.jpg"), TestJpegs.WithGps());
        var path = Path.Combine(dir.Path, "manifest.json");
        File.WriteAllText(path, """{"version":1,"cases":[null]}""");

        var refused = Assert.Throws<EvalSetException>(() => EvalSet.Load(path));
        Assert.Contains("null entry", refused.Message, StringComparison.Ordinal);

        File.WriteAllText(path, """{"version":1,"cases":[]}""");
        var problems = EvalSet.Problems(EvalSet.Load(path), dir.Path);

        Assert.Equal(
            [
                "photos/nested/deep.jpg isn't in the manifest. Add photos with the 'add' command, which strips them.",
                "photos/stray.jpg isn't in the manifest. Add photos with the 'add' command, which strips them.",
            ],
            problems);
    }

    [Fact]
    public void A_linked_folder_is_reported_instead_of_followed()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "photos"));
        // A link back to the set's own folder would loop forever if the check followed it.
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(dir.Path, "photos", "loop"), dir.Path);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Windows without Developer Mode or the symlink privilege can't create one; there's nothing to test then.
            Assert.Skip($"This machine can't create symbolic links: {e.Message}");
        }
        var path = Path.Combine(dir.Path, "manifest.json");
        File.WriteAllText(path, """{"version":1,"cases":[]}""");

        var problems = EvalSet.Problems(EvalSet.Load(path), dir.Path);

        Assert.Equal(["photos/loop is a link. The photos folder holds only photos the 'add' command wrote."], problems);
    }

    [Fact]
    public void A_linked_photos_folder_and_a_non_empty_gitkeep_are_reported()
    {
        using var dir = new TempDir();
        using var elsewhere = new TempDir();
        var path = Path.Combine(dir.Path, "manifest.json");
        File.WriteAllText(path, """{"version":1,"cases":[]}""");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(dir.Path, "photos"), elsewhere.Path);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"This machine can't create symbolic links: {e.Message}");
        }

        Assert.Equal(["photos is a link. It must be a plain folder in the eval set."], EvalSet.Problems(EvalSet.Load(path), dir.Path));

        Directory.Delete(Path.Combine(dir.Path, "photos"));
        Directory.CreateDirectory(Path.Combine(dir.Path, "photos"));
        File.WriteAllBytes(Path.Combine(dir.Path, "photos", ".gitkeep"), TestJpegs.WithGps());

        Assert.Equal(["photos/.gitkeep must be empty."], EvalSet.Problems(EvalSet.Load(path), dir.Path));
    }

    [Fact]
    public void Saving_leaves_no_temporary_file_behind()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "manifest.json");

        EvalSet.Save(path, new EvalManifest(1, []));
        EvalSet.Save(path, new EvalManifest(1, []));

        Assert.Equal(["manifest.json"], Directory.EnumerateFiles(dir.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void Prepare_strips_the_location_and_refuses_sideways_or_oversized_photos()
    {
        var stripped = EvalPhotos.Prepare(TestJpegs.WithGps(), out var problem);

        Assert.Null(problem);
        Assert.True(JpegMetadata.IsStripped(stripped!));
        Assert.DoesNotContain(TestJpegs.GpsText, System.Text.Encoding.ASCII.GetString(stripped!), StringComparison.Ordinal);

        Assert.Null(EvalPhotos.Prepare(TestJpegs.WithGps(orientation: 6), out problem));
        Assert.Contains("sideways", problem, StringComparison.Ordinal);

        Assert.NotNull(EvalPhotos.Prepare(TestJpegs.Plain(2048, 1536), out _));
        Assert.Null(EvalPhotos.Prepare(TestJpegs.Plain(1536, 2049), out problem));
        Assert.Contains("larger than the app sends", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_size_is_read_from_the_frame_header()
    {
        Assert.Equal((4000, 3000), EvalPhotos.Size(TestJpegs.WithGps(width: 4000, height: 3000)));
        Assert.Null(EvalPhotos.Size([0xFF, 0xD8, 0xFF, 0xD9]));
    }

    [Fact]
    public void Eval_photos_are_capped_at_the_size_the_app_captures()
    {
        Assert.Equal(IPhotoCapture.PhotoMaxSide, EvalPhotos.MaxSide);
    }

    /// <summary>The set committed to the repository is always usable, and never carries a photo's location.</summary>
    [Fact]
    public void The_committed_eval_set_is_valid()
    {
        var folder = Path.Combine(RepositoryRoot(), "evals", "label-ocr");

        Assert.Empty(EvalSet.Problems(EvalSet.Load(Path.Combine(folder, "manifest.json")), folder));
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Health360.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("h360-evals-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
