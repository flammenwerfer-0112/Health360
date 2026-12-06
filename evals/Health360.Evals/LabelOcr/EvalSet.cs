using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Health360.Contracts.Ai;

namespace Health360.Evals.LabelOcr;

/// <summary>
/// The label OCR eval set: <c>evals/label-ocr/manifest.json</c>, one entry per photo with the values printed on its
/// label (evals/label-ocr/README.md).
/// </summary>
public sealed record EvalManifest(int Version, IReadOnlyList<EvalCase> Cases);

/// <summary>
/// One photo and what its label says.
/// </summary>
/// <param name="Id">Lowercase letters, digits and dashes; also the photo's file name.</param>
/// <param name="Photo">The photo, relative to the eval set folder: <c>photos/&lt;id&gt;.jpg</c>.</param>
/// <param name="Sha256">The photo's SHA-256, so expected values can't silently go with a replaced photo.</param>
/// <param name="Format">The label's layout: <c>us</c>, <c>eu</c>, <c>uk</c> or <c>other</c>.</param>
/// <param name="Conditions">What makes the photo hard, from <see cref="EvalSet.KnownConditions"/>.</param>
/// <param name="Verified">
/// True once a person has checked <paramref name="Expected"/> against the label itself. Only verified cases are run
/// and scored by default.
/// </param>
/// <param name="Notes">Anything a reader of the results should know, such as a value printed twice.</param>
/// <param name="Expected">
/// What a perfect reading returns, in the shape of <see cref="LabelOcrOutput"/>: values as printed, null where the
/// label doesn't print a value or it can't be read in this photo. <c>readable: false</c> for a photo with no label.
/// </param>
public sealed record EvalCase(
    string Id,
    string Photo,
    string Sha256,
    string? Format = null,
    IReadOnlyList<string>? Conditions = null,
    bool Verified = false,
    string? Notes = null,
    LabelOcrOutput? Expected = null);

/// <summary>Reading, writing and checking the eval set.</summary>
public static partial class EvalSet
{
    public const int CurrentVersion = 1;

    /// <summary>The size of the set the step's exit criterion asks for (PLAN.md §3, step 3).</summary>
    public const int ExitCriterionCases = 50;

    public static readonly IReadOnlySet<string> KnownFormats = new HashSet<string>(StringComparer.Ordinal) { "us", "eu", "uk", "other" };

    public static readonly IReadOnlySet<string> KnownConditions = new HashSet<string>(StringComparer.Ordinal)
    {
        "glare", "curved", "low-light", "angled", "blurry", "small-print", "cropped", "multilingual", "dual-column", "no-label",
    };

    /// <summary>
    /// Strict, like the model's own output: a missing, misspelt or unknown property is an error rather than a silent
    /// null, so a typo in a hand-written expected value can't pass as "not printed".
    /// </summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly LabelOcrOutputValidator ExpectedValidator = new();

    public static EvalManifest Load(string path)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<EvalManifest>(File.ReadAllText(path), Json)
                ?? throw new EvalSetException($"{path} is empty.");
            // The deserializer doesn't enforce element nullability, so refuse a null entry here, before any command reads it.
            return manifest.Cases.Any(c => c is null)
                ? throw new EvalSetException($"{path} is not a valid manifest: cases holds a null entry.")
                : manifest;
        }
        catch (JsonException e)
        {
            throw new EvalSetException($"{path} is not a valid manifest: {e.Message}");
        }
    }

    /// <summary>Whether a path is a symbolic link, junction or other reparse point (false when it doesn't exist).</summary>
    /// <param name="path">The path to look at.</param>
    /// <returns>True for a link.</returns>
    public static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.Exists || Directory.Exists(path)
            ? info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
            : info.LinkTarget is not null;
    }

    /// <summary>Writes the manifest to a temporary file and moves it into place, so an interrupted save leaves the old manifest whole.</summary>
    /// <param name="path">The manifest path.</param>
    /// <param name="manifest">The manifest to save.</param>
    public static void Save(string path, EvalManifest manifest)
    {
        // A unique name per save, so two saves never move each other's temporary file.
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(manifest, Json) + "\n");
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// What is wrong with the manifest, or nothing. With <paramref name="folder"/>, each photo is also checked: present,
    /// matching its hash, stripped of every kind of metadata (so no location can be committed), and no larger than the
    /// app sends.
    /// </summary>
    public static IReadOnlyList<string> Problems(EvalManifest manifest, string? folder)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var problems = new List<string>();
        if (folder is not null && IsLink(Path.Combine(folder, "photos")))
        {
            // Photos read through a link could sit anywhere, so don't read them at all.
            problems.Add("photos is a link. It must be a plain folder in the eval set.");
            folder = null;
        }

        if (manifest.Version != CurrentVersion)
        {
            problems.Add($"version must be {CurrentVersion}.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in manifest.Cases)
        {
            var at = $"case '{c.Id}'";
            if (!IdPattern().IsMatch(c.Id))
            {
                problems.Add($"{at}: the id must be 1 to 80 lowercase letters, digits and dashes.");
            }

            if (!ids.Add(c.Id))
            {
                problems.Add($"{at}: the id is used twice.");
            }

            if (c.Photo != PhotoPath(c.Id))
            {
                problems.Add($"{at}: photo must be '{PhotoPath(c.Id)}'.");
            }

            if (!HashPattern().IsMatch(c.Sha256))
            {
                problems.Add($"{at}: sha256 must be 64 lowercase hex digits.");
            }

            if (c.Format is { } format && !KnownFormats.Contains(format))
            {
                problems.Add($"{at}: format must be one of {string.Join(", ", KnownFormats)}.");
            }

            foreach (var condition in c.Conditions ?? [])
            {
                if (!KnownConditions.Contains(condition))
                {
                    problems.Add($"{at}: unknown condition '{condition}' (known: {string.Join(", ", KnownConditions)}).");
                }
            }

            if (c.Verified && c.Expected is null)
            {
                problems.Add($"{at}: a verified case needs its expected values.");
            }

            if (c.Expected is { } expected)
            {
                foreach (var error in ExpectedValidator.Validate(expected).Errors)
                {
                    problems.Add($"{at}: expected.{error.PropertyName}: {error.ErrorMessage}");
                }
            }

            // Open the photo only when its path is a plain file inside the set: a valid id, the expected path, and no link.
            if (folder is not null && IdPattern().IsMatch(c.Id) && c.Photo == PhotoPath(c.Id))
            {
                if (IsLink(Path.Combine(folder, c.Photo)))
                {
                    problems.Add($"{at}: {c.Photo} is a link. The photos folder holds only photos the 'add' command wrote.");
                }
                else
                {
                    problems.AddRange(PhotoProblems(folder, c).Select(p => $"{at}: {p}"));
                }
            }
        }

        // A photo not listed in the manifest was never checked for metadata, so it may not sit in the folder.
        if (folder is not null && Directory.Exists(Path.Combine(folder, "photos")))
        {
            var listed = manifest.Cases.Select(c => Path.GetFullPath(Path.Combine(folder, c.Photo))).ToHashSet(StringComparer.Ordinal);
            var photos = Path.Combine(folder, "photos");
            var pending = new Stack<string>([photos]);
            var found = new List<string>();
            // Walk by hand rather than recurse with the framework, which follows directory links and can loop on a cycle.
            while (pending.TryPop(out var dir))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    var info = new FileInfo(entry);
                    var relative = $"photos/{Path.GetRelativePath(photos, entry).Replace('\\', '/')}";
                    if (IsLink(entry))
                    {
                        found.Add($"{relative} is a link. The photos folder holds only photos the 'add' command wrote.");
                    }
                    else if (info.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        pending.Push(entry);
                    }
                    else if (relative == "photos/.gitkeep")
                    {
                        if (info.Length != 0)
                        {
                            found.Add("photos/.gitkeep must be empty.");
                        }
                    }
                    else if (!listed.Contains(Path.GetFullPath(entry)))
                    {
                        found.Add($"{relative} isn't in the manifest. Add photos with the 'add' command, which strips them.");
                    }
                }
            }

            problems.AddRange(found.Order(StringComparer.Ordinal));
        }

        return problems;
    }

    public static string PhotoPath(string id) => $"photos/{id}.jpg";

    private static IEnumerable<string> PhotoProblems(string folder, EvalCase c)
    {
        var path = Path.Combine(folder, c.Photo);
        if (!File.Exists(path))
        {
            yield return $"{c.Photo} is missing.";
            yield break;
        }

        var bytes = File.ReadAllBytes(path);
        if (EvalPhotos.Sha256(bytes) != c.Sha256)
        {
            yield return $"{c.Photo} doesn't match its sha256: the photo changed, so check its expected values again and run 'add' again.";
        }

        if (EvalPhotos.Problem(bytes, requireStripped: true) is { } problem)
        {
            yield return $"{c.Photo}: {problem}";
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,79}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex HashPattern();
}

public sealed class EvalSetException(string message) : Exception(message);
