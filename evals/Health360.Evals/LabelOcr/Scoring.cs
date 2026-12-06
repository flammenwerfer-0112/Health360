using System.Globalization;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;

namespace Health360.Evals.LabelOcr;

/// <summary>How one value compares with the label.</summary>
public enum CellResult
{
    /// <summary>The same value, or null where the label prints none (or none can be read).</summary>
    Correct,

    /// <summary>A value, but not the printed one: a misread.</summary>
    Wrong,

    /// <summary>Null where the label prints a value. Allowed by the prompt when unsure, so it's counted apart.</summary>
    Missed,

    /// <summary>A value where the label prints none: a guess or a calculation the prompt forbids.</summary>
    Hallucinated,
}

/// <summary>One compared value. <see cref="Column"/> is null for a value outside the two columns.</summary>
public sealed record CellScore(string Field, LabelColumn? Column, CellResult Result, bool Flagged, string? Expected, string? Actual)
{
    /// <summary>A value was given and it is wrong: what the label checks are there to catch.</summary>
    public bool Misread => Result is CellResult.Wrong or CellResult.Hallucinated;
}

public sealed record CaseScore(string Id, string Outcome, bool ExpectedReadable, bool? ActualReadable, IReadOnlyList<CellScore> Cells)
{
    /// <summary>Every headline value of this photo is exact, or a photo with no label was read as one with none.</summary>
    public bool HeadlineCorrect => ExpectedReadable
        ? Cells.Where(c => Scoring.Headline.Contains(c.Field)).All(c => c.Result == CellResult.Correct)
        : ActualReadable == false;
}

public sealed record FieldScore(string Field, int Cells, int Correct, int Wrong, int Missed, int Hallucinated)
{
    /// <summary>The share of exact matches, or null with no values to compare.</summary>
    public double? Accuracy => Cells == 0 ? null : (double)Correct / Cells;
}

/// <summary>Photos with a label read as having one, and photos without read as having none.</summary>
public sealed record ReadableScore(int TruePositive, int FalseNegative, int TrueNegative, int FalsePositive);

/// <summary>
/// How well the label checks point at misreads, over numeric values (serving size and the two columns). Recall:
/// <see cref="FlaggedMisreads"/> of <see cref="Misreads"/>. Precision: <see cref="FlaggedMisreads"/> of
/// <see cref="Flagged"/>.
/// </summary>
public sealed record FlagScore(int Misreads, int FlaggedMisreads, int Flagged)
{
    public double? Recall => Misreads == 0 ? null : (double)FlaggedMisreads / Misreads;

    public double? Precision => Flagged == 0 ? null : (double)FlaggedMisreads / Flagged;
}

public sealed record EvalSummary(
    int Cases,
    IReadOnlyDictionary<string, int> Outcomes,
    IReadOnlyList<FieldScore> Fields,
    int HeadlineCorrectCases,
    ReadableScore Readable,
    FlagScore Flags,
    long InputTokens,
    long OutputTokens,
    IReadOnlyList<CaseScore> CaseScores)
{
    public IReadOnlyList<FieldScore> Headline => [.. Scoring.Headline.Select(h => Fields.Single(f => f.Field == h))];

    /// <summary>Misread values given where the label prints none, as a share of all numeric values compared.</summary>
    public double? HallucinationRate
    {
        get
        {
            var numeric = Fields.Where(f => Scoring.Numeric.Contains(f.Field)).ToList();
            var cells = numeric.Sum(f => f.Cells);
            return cells == 0 ? null : (double)numeric.Sum(f => f.Hallucinated) / cells;
        }
    }
}

/// <summary>
/// Scores readings against the eval set. Values are compared exactly, as printed: the prompt asks for copies, not
/// calculations. A null where the label prints nothing is a correct answer, so it counts.
/// </summary>
public static class Scoring
{
    /// <summary>The values the step's exit criterion names: serving size, kcal, protein, carbs and fat.</summary>
    public static readonly IReadOnlyList<string> Headline = ["servingSize", "energyKcal", "protein", "carbohydrate", "fat"];

    /// <summary>The share of exact matches each headline value needs (PLAN.md §3, step 3).</summary>
    public const double ExitAccuracy = 0.90;

    public static readonly IReadOnlyList<string> Nutrients =
        ["energyKcal", "energyKj", "protein", "carbohydrate", "fat", "fiber", "sugarAlcohols", "alcohol", "organicAcids"];

    public static readonly IReadOnlyList<string> Numeric = ["servingSize", .. Nutrients];

    public static readonly IReadOnlyList<string> AllFields =
        [.. Numeric, "servingSizeText", "per100Unit", "productName", "allergens"];

    /// <summary>
    /// Scores each verified case that has a result for the same photo. Cases without one (not run, or run on a photo
    /// since replaced) are left out, so a baseline and a run are compared on the photos they share.
    /// </summary>
    public static EvalSummary Score(IEnumerable<EvalCase> cases, IEnumerable<EvalCaseResult> results)
    {
        var byId = results.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var scored = new List<CaseScore>();
        var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long input = 0, output = 0;
        foreach (var c in cases)
        {
            if (!c.Verified || c.Expected is null || !byId.TryGetValue(c.Id, out var result) || result.PhotoSha256 != c.Sha256)
            {
                continue;
            }

            outcomes[result.Outcome] = outcomes.GetValueOrDefault(result.Outcome) + 1;
            input += result.InputTokens;
            output += result.OutputTokens;
            scored.Add(ScoreCase(c.Id, c.Expected, result));
        }

        var cells = scored.SelectMany(s => s.Cells).ToList();
        var fields = AllFields.Select(f =>
        {
            var of = cells.Where(c => c.Field == f).ToList();
            return new FieldScore(f, of.Count, Count(of, CellResult.Correct), Count(of, CellResult.Wrong), Count(of, CellResult.Missed), Count(of, CellResult.Hallucinated));
        }).ToList();

        var readable = new ReadableScore(
            scored.Count(s => s.ExpectedReadable && s.ActualReadable == true),
            scored.Count(s => s.ExpectedReadable && s.ActualReadable != true),
            scored.Count(s => !s.ExpectedReadable && s.ActualReadable == false),
            scored.Count(s => !s.ExpectedReadable && s.ActualReadable == true));

        var numeric = cells.Where(c => Numeric.Contains(c.Field)).ToList();
        var flags = new FlagScore(numeric.Count(c => c.Misread), numeric.Count(c => c.Misread && c.Flagged), numeric.Count(c => c.Flagged));

        return new EvalSummary(scored.Count, outcomes, fields, scored.Count(s => s.HeadlineCorrect), readable, flags, input, output, scored);
    }

    /// <summary>Why the run doesn't meet the step's exit criterion, or nothing when it does.</summary>
    public static IReadOnlyList<string> ExitCriterionFailures(EvalSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var failures = new List<string>();
        // Photos with no label add nothing to the headline accuracies, so they don't count toward the 50.
        var labels = summary.CaseScores.Count(c => c.ExpectedReadable);
        if (labels < EvalSet.ExitCriterionCases)
        {
            failures.Add($"{labels} verified photos with a label scored; the exit criterion needs at least {EvalSet.ExitCriterionCases}.");
        }

        foreach (var field in summary.Headline)
        {
            if (field.Accuracy is not { } accuracy || accuracy < ExitAccuracy)
            {
                failures.Add($"{field.Field}: {Percent(field.Accuracy)} exact, below {Percent(ExitAccuracy)}.");
            }
        }

        return failures;
    }

    /// <summary>
    /// How <paramref name="current"/> is worse than <paramref name="baseline"/> (both scored on the same photos), beyond
    /// <paramref name="maxDropPoints"/> percentage points: a headline value's accuracy, or the hallucination rate.
    /// </summary>
    public static IReadOnlyList<string> Regressions(EvalSummary current, EvalSummary baseline, double maxDropPoints)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(baseline);
        // A tiny tolerance, so a drop of exactly the allowance isn't failed by binary rounding (0.26 - 0.02 > 0.24).
        var slack = (maxDropPoints / 100) + 1e-9;
        var regressions = new List<string>();
        foreach (var field in current.Headline)
        {
            var before = baseline.Headline.Single(f => f.Field == field.Field).Accuracy;
            if (before is { } b && field.Accuracy is { } a && a < b - slack)
            {
                regressions.Add($"{field.Field}: {Percent(a)} exact, down from {Percent(b)}.");
            }
        }

        if (current.HallucinationRate is { } rate && baseline.HallucinationRate is { } previous && rate > previous + slack)
        {
            regressions.Add($"Hallucinated values: {Percent(rate)} of numeric values, up from {Percent(previous)}.");
        }

        return regressions;
    }

    public static string Percent(double? share) =>
        share is { } s ? (s * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "n/a";

    private static int Count(List<CellScore> cells, CellResult result) => cells.Count(c => c.Result == result);

    private static CaseScore ScoreCase(string id, LabelOcrOutput expected, EvalCaseResult result)
    {
        var actual = result.Outcome == "Ok" ? result.Reading : null;
        if (!expected.Readable)
        {
            return new CaseScore(id, result.Outcome, false, actual?.Readable, []);
        }

        // A failed call, or a label read as no label, gives nothing: every printed value is then missed.
        var read = actual is { Readable: true } ? actual : null;
        var issues = read is null ? [] : result.Issues;
        var cells = new List<CellScore>
        {
            Compare("servingSize", null, Amount(expected.ServingSize, expected.ServingSizeUnit), Amount(read?.ServingSize, read?.ServingSizeUnit),
                Flagged(issues, LabelField.ServingSize, null)),
            Compare("servingSizeText", null, Normalize(expected.ServingSizeText), Normalize(read?.ServingSizeText), false),
            Compare("per100Unit", null, expected.Per100Unit, read?.Per100Unit, false),
            Compare("productName", null, Normalize(expected.ProductName), Normalize(read?.ProductName), false),
            Compare("allergens", null, Allergens(expected.Allergens), Allergens(read?.Allergens), false),
        };

        foreach (var column in new[] { LabelColumn.PerServing, LabelColumn.Per100 })
        {
            var e = Column(expected, column);
            var a = read is null ? null : Column(read, column);
            if (e is null && a is null)
            {
                continue;
            }

            foreach (var nutrient in Nutrients)
            {
                cells.Add(Compare(nutrient, column, Number(Value(e, nutrient)), Number(Value(a, nutrient)), Flagged(issues, Field(nutrient), column)));
            }
        }

        return new CaseScore(id, result.Outcome, true, actual?.Readable, cells);
    }

    private static CellScore Compare(string field, LabelColumn? column, string? expected, string? actual, bool flagged)
    {
        var result = (expected, actual) switch
        {
            (null, null) => CellResult.Correct,
            (null, _) => CellResult.Hallucinated,
            (_, null) => CellResult.Missed,
            _ => string.Equals(expected, actual, StringComparison.Ordinal) ? CellResult.Correct : CellResult.Wrong,
        };

        // A flag only means something on a value that was given.
        return new CellScore(field, column, result, flagged && actual is not null, expected, actual);
    }

    // Numbers are compared through their shortest round-trip form: label values are short decimals, copied exactly.
    private static string? Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture);

    private static string? Amount(double? value, string? unit) => value is null && unit is null ? null : $"{Number(value)} {unit}";

    /// <summary>Case, spacing and the space before a unit don't count: "2/3 Cup (55 g)" is "2/3 cup (55g)".</summary>
    private static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var collapsed = string.Join(' ', text.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return System.Text.RegularExpressions.Regex.Replace(collapsed, @"(\d) (g|ml|mg|oz|fl oz|kg|l)\b", "$1$2");
    }

    private static string? Allergens(IReadOnlyList<string>? allergens)
    {
        var set = (allergens ?? []).Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return set.Count == 0 ? null : string.Join(", ", set);
    }

    private static bool Flagged(IReadOnlyList<LabelIssue> issues, LabelField field, LabelColumn? column) =>
        issues.Any(i => i.Fields.Contains(field) && (i.Column is null || column is null || i.Column == column));

    private static LabelOcrValues? Column(LabelOcrOutput output, LabelColumn column) =>
        column == LabelColumn.PerServing ? output.PerServing : output.Per100;

    private static double? Value(LabelOcrValues? values, string nutrient) => values is null ? null : nutrient switch
    {
        "energyKcal" => values.EnergyKcal,
        "energyKj" => values.EnergyKj,
        "protein" => values.Protein,
        "carbohydrate" => values.Carbohydrate,
        "fat" => values.Fat,
        "fiber" => values.Fiber,
        "sugarAlcohols" => values.SugarAlcohols,
        "alcohol" => values.Alcohol,
        "organicAcids" => values.OrganicAcids,
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient), nutrient, null),
    };

    private static LabelField Field(string nutrient) => nutrient switch
    {
        "energyKcal" => LabelField.EnergyKcal,
        "energyKj" => LabelField.EnergyKj,
        "protein" => LabelField.Protein,
        "carbohydrate" => LabelField.Carbohydrate,
        "fat" => LabelField.Fat,
        "fiber" => LabelField.Fiber,
        "sugarAlcohols" => LabelField.SugarAlcohols,
        "alcohol" => LabelField.Alcohol,
        "organicAcids" => LabelField.OrganicAcids,
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient), nutrient, null),
    };
}
