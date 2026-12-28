using System.Globalization;
using Health360.Server.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Health360.Evals.LabelOcr;

/// <summary>The <c>label-ocr</c> commands. Exit codes: 0 done, 1 a check or gate failed, 2 bad usage or setup.</summary>
public static class LabelOcrCommand
{
    public const string Usage = """
        Usage: dotnet run --project evals/Health360.Evals -- label-ocr <command> [options]

          add <folder> [--format us|eu|uk|other] [--conditions a,b]
              Strips each JPEG in <folder> and adds it to the set, unverified, with no expected values yet.
          check [--require-exit]
              Checks the manifest and every photo (hash, metadata stripped, size). No API calls.
          run [--model M] [--concurrency N] [--only id,id] [--include-unverified]
              [--out file.json] [--baseline file.json] [--max-drop P] [--require-exit] [--summary file.md]
              Reads every verified photo with the live API (needs ANTHROPIC_API_KEY), then scores it.
          score <results.json> [--baseline file.json] [--max-drop P] [--require-exit] [--summary file.md]
              Scores a saved run again against the current manifest. No API calls.
          draft <results.json>
              Copies a run's readings into the expected values of unverified cases that have none, to correct by hand.

          --dir <folder>  The eval set (default: evals/label-ocr in this repository).
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        Options options;
        try
        {
            options = Options.Parse(args);
            options.RejectUnknown();
        }
        catch (ArgumentException e)
        {
            await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(Usage, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        try
        {
            var folder = options.Get("dir") ?? DefaultFolder();
            var manifestPath = Path.Combine(folder, "manifest.json");
            return options.Command switch
            {
                "add" => Add(options, folder, manifestPath, output, error),
                "check" => Check(options, folder, manifestPath, output, error),
                "run" => await LiveRunAsync(options, folder, manifestPath, output, error, cancellationToken).ConfigureAwait(false),
                "score" => Score(options, folder, manifestPath, output, error),
                "draft" => Draft(options, manifestPath, output),
                _ => throw new ArgumentException($"Unknown command '{options.Command}'."),
            };
        }
        catch (EvalSetException e)
        {
            await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch (ArgumentException e)
        {
            await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(Usage, cancellationToken).ConfigureAwait(false);
            return 2;
        }
    }

    private static int Add(Options options, string folder, string manifestPath, TextWriter output, TextWriter error)
    {
        var source = options.Positional(0, "add needs the folder of photos to add.");
        var format = options.Get("format");
        if (format is not null && !EvalSet.KnownFormats.Contains(format))
        {
            throw new ArgumentException($"--format must be one of {string.Join(", ", EvalSet.KnownFormats)}.");
        }

        var conditions = options.List("conditions");
        if (conditions.FirstOrDefault(c => !EvalSet.KnownConditions.Contains(c)) is { } unknown)
        {
            throw new ArgumentException($"Unknown condition '{unknown}' (known: {string.Join(", ", EvalSet.KnownConditions)}).");
        }

        var manifest = EvalSet.Load(manifestPath);
        var cases = manifest.Cases.ToList();
        if (EvalSet.IsLink(Path.Combine(folder, "photos")))
        {
            throw new EvalSetException("photos is a link. It must be a plain folder in the eval set, so photos aren't written elsewhere.");
        }

        Directory.CreateDirectory(Path.Combine(folder, "photos"));
        var failed = 0;
        foreach (var file in Directory.EnumerateFiles(source).Where(IsJpegName).Order(StringComparer.Ordinal))
        {
            var id = IdFrom(Path.GetFileNameWithoutExtension(file));
            if (id.Length == 0)
            {
                error.WriteLine($"{Path.GetFileName(file)}: the file name has no letters or digits (a-z, 0-9) to make an id from. Rename the file.");
                failed++;
                continue;
            }

            var jpeg = EvalPhotos.Prepare(File.ReadAllBytes(file), out var problem);
            if (jpeg is null)
            {
                error.WriteLine($"{Path.GetFileName(file)}: {problem}");
                failed++;
                continue;
            }

            var sha = EvalPhotos.Sha256(jpeg);
            if (cases.FindIndex(c => c.Id == id) is var at and >= 0)
            {
                if (cases[at].Sha256 == sha)
                {
                    var listed = Path.Combine(folder, cases[at].Photo);
                    if (!File.Exists(listed) && !Directory.Exists(listed) && !EvalSet.IsLink(listed) && cases[at].Photo == EvalSet.PhotoPath(id))
                    {
                        // The manifest lists this exact photo but the file is gone: put it back.
                        File.WriteAllBytes(listed, jpeg);
                        output.WriteLine($"{id}: already in the set; its missing photo was restored.");
                    }
                    else if (!File.Exists(listed) || EvalSet.IsLink(listed) || EvalPhotos.Sha256(File.ReadAllBytes(listed)) != sha)
                    {
                        error.WriteLine($"{Path.GetFileName(file)}: {cases[at].Photo} no longer matches the manifest and was left alone. Check what changed it, move it away, then add again.");
                        failed++;
                    }
                    else
                    {
                        output.WriteLine($"{id}: already in the set.");
                    }

                    continue;
                }

                error.WriteLine($"{Path.GetFileName(file)}: the id '{id}' is taken by another photo. Rename the file.");
                failed++;
                continue;
            }

            var destination = Path.Combine(folder, EvalSet.PhotoPath(id));
            if (File.Exists(destination) || EvalSet.IsLink(destination))
            {
                // A file the manifest doesn't list (or a link) already sits there; don't write through or over it.
                error.WriteLine($"{Path.GetFileName(file)}: {EvalSet.PhotoPath(id)} already exists but isn't in the manifest, so it was left alone. Check whose file it is; to add this photo, rename it or move that file away.");
                failed++;
                continue;
            }

            File.WriteAllBytes(destination, jpeg);
            cases.Add(new EvalCase(id, EvalSet.PhotoPath(id), sha, format, conditions.Length == 0 ? null : conditions));
            output.WriteLine($"{id}: added, metadata stripped.");
        }

        EvalSet.Save(manifestPath, manifest with { Cases = cases });
        output.WriteLine($"{cases.Count} photos in the set, {cases.Count(c => c.Verified)} verified.");
        return failed == 0 ? 0 : 1;
    }

    private static int Check(Options options, string folder, string manifestPath, TextWriter output, TextWriter error)
    {
        var manifest = EvalSet.Load(manifestPath);
        var problems = EvalSet.Problems(manifest, folder);
        foreach (var problem in problems)
        {
            error.WriteLine(problem);
        }

        var verified = manifest.Cases.Count(c => c.Verified);
        // Photos with no label add nothing to the headline accuracies, so they don't count toward the 50.
        var labels = manifest.Cases.Count(c => c.Verified && c.Expected?.Readable == true);
        output.WriteLine($"{manifest.Cases.Count} photos, {verified} verified ({labels} with a label), {problems.Count} problems.");
        if (options.Flag("require-exit") && labels < EvalSet.ExitCriterionCases)
        {
            error.WriteLine($"The exit criterion needs at least {EvalSet.ExitCriterionCases} verified photos with a label.");
            return 1;
        }

        return problems.Count == 0 ? 0 : 1;
    }

    private static async Task<int> LiveRunAsync(Options options, string folder, string manifestPath, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var manifest = LoadChecked(manifestPath, folder, error);
        if (manifest is null)
        {
            return 1;
        }

        // Options first, so a bad one is reported even when there is nothing to run.
        var model = options.Get("model");
        var concurrency = options.Int("concurrency", 4);
        var only = options.List("only");
        var cases = manifest.Cases
            .Where(c => (c.Verified || options.Flag("include-unverified")) && (only.Length == 0 || only.Contains(c.Id)))
            .ToList();
        if (cases.Count == 0)
        {
            // Nothing measured is not a pass.
            error.WriteLine("No photos to run: add photos and mark their expected values verified (evals/label-ocr/README.md).");
            return 1;
        }

        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddInMemoryCollection(model is null ? [] : [new("Anthropic:Model", model)])
            .Build();
        var services = new ServiceCollection()
            .AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
        services.AddClaude(configuration);
        await using var provider = services.BuildServiceProvider();
        var anthropic = provider.GetRequiredService<IOptions<AnthropicOptions>>().Value;
        if (string.IsNullOrWhiteSpace(anthropic.ApiKey))
        {
            await error.WriteLineAsync("Set ANTHROPIC_API_KEY (or Anthropic__ApiKey) to run against the live API.", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var reader = provider.GetRequiredService<LabelOcrReader>();
        await output.WriteLineAsync($"Reading {cases.Count} photos with {anthropic.Model}, {concurrency} at a time.", cancellationToken).ConfigureAwait(false);
        var results = await EvalRunner.RunAsync(
            cases,
            c => File.ReadAllBytes(Path.Combine(folder, c.Photo)),
            // No consent callback: these are eval photos, not a user's, so the SDK may retry a failed transfer.
            (jpeg, ct) => reader.ReadAsync(jpeg, null, ct),
            concurrency,
            anthropic.Model,
            TimeProvider.System,
            output.WriteLine,
            cancellationToken).ConfigureAwait(false);

        var outPath = options.Get("out") ?? Path.Combine(
            folder, "results", $"{results.StartedAt.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{anthropic.Model}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, System.Text.Json.JsonSerializer.Serialize(results, EvalSet.Json) + "\n", cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"Results: {outPath}", cancellationToken).ConfigureAwait(false);
        return Report(options, manifest, results, Path.ChangeExtension(outPath, ".md"), output, error);
    }

    private static int Score(Options options, string folder, string manifestPath, TextWriter output, TextWriter error)
    {
        var resultsPath = options.Positional(0, "score needs a results file.");
        var manifest = LoadChecked(manifestPath, folder, error);
        return manifest is null ? 1 : Report(options, manifest, LoadResults(resultsPath), Path.ChangeExtension(resultsPath, ".md"), output, error);
    }

    private static int Draft(Options options, string manifestPath, TextWriter output)
    {
        var results = LoadResults(options.Positional(0, "draft needs a results file.")).Cases.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var manifest = EvalSet.Load(manifestPath);
        var drafted = 0;
        var cases = manifest.Cases.Select(c =>
        {
            if (c.Verified || c.Expected is not null || !results.TryGetValue(c.Id, out var r) || r.PhotoSha256 != c.Sha256 || r.Reading is null)
            {
                return c;
            }

            drafted++;
            return c with { Expected = r.Reading };
        }).ToList();
        EvalSet.Save(manifestPath, manifest with { Cases = cases });
        output.WriteLine($"Drafted expected values for {drafted} unverified photos from the model's readings. " +
            "Check every value against the label, correct it, then set verified to true.");
        return 0;
    }

    private static int Report(Options options, EvalManifest manifest, EvalResults results, string reportPath, TextWriter output, TextWriter error)
    {
        var summary = Scoring.Score(manifest.Cases, results.Cases);
        var exitFailures = Scoring.ExitCriterionFailures(summary);
        IReadOnlyList<string>? regressions = null;
        string? baselineNote = null;
        if (options.Get("baseline") is { } baselinePath)
        {
            if (File.Exists(baselinePath))
            {
                var baseline = LoadResults(baselinePath);
                // Both scored on the photos they share, against today's expected values.
                var shared = results.Cases.Where(r => baseline.Cases.Any(b => b.Id == r.Id && b.PhotoSha256 == r.PhotoSha256)).ToList();
                var current = Scoring.Score(manifest.Cases, shared);
                var before = Scoring.Score(manifest.Cases, baseline.Cases.Where(b => shared.Any(r => r.Id == b.Id)));
                regressions = current.Cases == 0
                    ? ["The run shares no scored photos with the baseline, so nothing was compared. Replace the baseline with a run on the current photos."]
                    : Scoring.Regressions(current, before, options.Double("max-drop", 2));
                baselineNote = $"Baseline {Path.GetFileName(baselinePath)} ({baseline.RequestedModel ?? "unknown model"}, {baseline.StartedAt:yyyy-MM-dd}), compared on {current.Cases} shared photos, allowing {options.Double("max-drop", 2).ToString(CultureInfo.InvariantCulture)} points of noise.";
            }
            else
            {
                baselineNote = $"No baseline at {baselinePath} yet, so nothing to compare with.";
            }
        }

        var markdown = LabelOcr.Report.Markdown(summary, results.RequestedModel, exitFailures, regressions, baselineNote);
        File.WriteAllText(reportPath, markdown);
        if (options.Get("summary") is { } summaryPath)
        {
            File.AppendAllText(summaryPath, markdown + "\n");
        }

        output.WriteLine(markdown);

        // A call that never reached the model (bad key, network, rate limit) says nothing about accuracy, so it fails
        // the run rather than pass as a missed reading. Refusals and invalid answers are the model's, and are scored.
        var unreached = results.Cases.Count(r => r.Outcome is nameof(ClaudeOutcome.UpstreamError) or nameof(ClaudeOutcome.RateLimited) or nameof(ClaudeOutcome.NotConfigured));
        if (unreached > 0)
        {
            error.WriteLine($"{unreached} of {results.Cases.Count} calls didn't reach the model (upstream error, rate limit or no key). Fix that and run again.");
        }

        var failed = unreached > 0 || (regressions?.Count ?? 0) > 0 || (options.Flag("require-exit") && exitFailures.Count > 0);
        if (failed)
        {
            error.WriteLine("The eval gate failed; see the report above.");
        }

        return failed ? 1 : 0;
    }

    private static EvalManifest? LoadChecked(string manifestPath, string folder, TextWriter error)
    {
        var manifest = EvalSet.Load(manifestPath);
        var problems = EvalSet.Problems(manifest, folder);
        foreach (var problem in problems)
        {
            error.WriteLine(problem);
        }

        return problems.Count == 0 ? manifest : null;
    }

    private static EvalResults LoadResults(string path)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<EvalResults>(File.ReadAllText(path), EvalSet.Json)
                ?? throw new EvalSetException($"{path} is empty.");
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new EvalSetException($"{path} is not a results file: {e.Message}");
        }
        catch (FileNotFoundException)
        {
            throw new EvalSetException($"{path} doesn't exist.");
        }
    }

    private static bool IsJpegName(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".JPG" or ".JPEG";

    /// <summary>A file name as an id: lowercase, anything but letters and digits turned into single dashes.</summary>
    public static string IdFrom(string name)
    {
        var chars = name.ToLowerInvariant().Select(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? ch : '-').ToArray();
        var id = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return id.Length > 80 ? id[..80].TrimEnd('-') : id;
    }

    private static string DefaultFolder()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Health360.slnx")))
            {
                return Path.Combine(dir.FullName, "evals", "label-ocr");
            }
        }

        throw new EvalSetException("Run from inside the repository, or pass --dir with the eval set folder.");
    }

    private sealed class Options
    {
        private readonly Dictionary<string, string?> named = new(StringComparer.Ordinal);
        private readonly List<string> positional = [];

        public string Command { get; private set; } = "";

        public static Options Parse(string[] args)
        {
            var options = new Options();
            if (args.Length == 0)
            {
                throw new ArgumentException("Name a command.");
            }

            options.Command = args[0];
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    var name = args[i][2..];
                    var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) && !IsFlag(name) ? args[++i] : null;
                    options.named[name] = value;
                }
                else
                {
                    options.positional.Add(args[i]);
                }
            }

            return options;
        }

        public string? Get(string name) => named.TryGetValue(name, out var value)
            ? value ?? throw new ArgumentException($"--{name} needs a value.")
            : null;

        public bool Flag(string name) => named.ContainsKey(name);

        public string[] List(string name) =>
            Get(name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

        public int Int(string name, int fallback) => Get(name) is { } v
            ? int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 ? n : throw new ArgumentException($"--{name} must be a whole number from 1.")
            : fallback;

        public double Double(string name, double fallback) => Get(name) is { } v
            ? double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : throw new ArgumentException($"--{name} must be a number from 0.")
            : fallback;

        public string Positional(int index, string missing) =>
            index < positional.Count ? positional[index] : throw new ArgumentException(missing);

        /// <summary>A misspelt option would silently skip the gate it names, so every name must be one the command reads.</summary>
        public void RejectUnknown()
        {
            string[] known = Command switch
            {
                "add" => ["dir", "format", "conditions"],
                "check" => ["dir", "require-exit"],
                "run" => ["dir", "model", "concurrency", "only", "include-unverified", "out", "baseline", "max-drop", "require-exit", "summary"],
                "score" => ["dir", "baseline", "max-drop", "require-exit", "summary"],
                "draft" => ["dir"],
                _ => [],
            };
            if (named.Keys.FirstOrDefault(n => !known.Contains(n)) is { } unknown)
            {
                throw new ArgumentException($"Unknown option --{unknown} for '{Command}'.");
            }
        }

        private static bool IsFlag(string name) => name is "include-unverified" or "require-exit";
    }
}
