using System.Globalization;
using System.Text;

namespace Health360.Evals.LabelOcr;

/// <summary>The scores as Markdown, for the console, the results folder and a CI job summary.</summary>
public static class Report
{
    public const int MaxMistakes = 150;

    public static string Markdown(
        EvalSummary summary,
        string? requestedModel,
        IReadOnlyList<string> exitFailures,
        IReadOnlyList<string>? regressions,
        string? baselineNote)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(exitFailures);
        var md = new StringBuilder();
        md.AppendLine("## Label OCR eval").AppendLine();
        md.Append(CultureInfo.InvariantCulture, $"Model requested: {requestedModel ?? "server default"}. ")
            .Append(CultureInfo.InvariantCulture, $"Photos scored: {summary.Cases} ({summary.CaseScores.Count(c => c.ExpectedReadable)} with a label). ")
            .Append(CultureInfo.InvariantCulture, $"Tokens: {summary.InputTokens:N0} in, {summary.OutputTokens:N0} out.")
            .AppendLine().AppendLine();

        md.AppendLine("### Exit criterion").AppendLine();
        md.Append(CultureInfo.InvariantCulture, $"At least {EvalSet.ExitCriterionCases} photos, and {Scoring.Percent(Scoring.ExitAccuracy)} exact match on each of serving size, kcal, protein, carbs and fat. ");
        md.AppendLine(exitFailures.Count == 0 ? "**Met.**" : "**Not met:**");
        foreach (var failure in exitFailures)
        {
            md.Append("- ").AppendLine(failure);
        }

        md.AppendLine().Append(CultureInfo.InvariantCulture, $"Photos with every headline value exact: {summary.HeadlineCorrectCases} of {summary.Cases}.").AppendLine().AppendLine();

        md.AppendLine("### Fields").AppendLine();
        md.AppendLine("| Field | Exact | Values | Wrong | Missed (null) | Hallucinated |");
        md.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var f in summary.Fields)
        {
            var name = Scoring.Headline.Contains(f.Field) ? $"**{f.Field}**" : f.Field;
            md.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {Scoring.Percent(f.Accuracy)} | {f.Cells} | {f.Wrong} | {f.Missed} | {f.Hallucinated} |");
        }

        md.AppendLine().AppendLine("Nutrient rows count one value per column the label (or the reading) has. A null where the label prints nothing is exact.").AppendLine();

        var flags = summary.Flags;
        md.AppendLine("### Doubtful-value flags").AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"Misread numeric values: {flags.Misreads}; flagged by the label checks: {flags.FlaggedMisreads} (recall {Scoring.Percent(flags.Recall)}).");
        md.AppendLine(CultureInfo.InvariantCulture, $"Flagged values: {flags.Flagged}; misread: {flags.FlaggedMisreads} (precision {Scoring.Percent(flags.Precision)}).");
        md.AppendLine(CultureInfo.InvariantCulture, $"Hallucination rate: {Scoring.Percent(summary.HallucinationRate)} of numeric values.").AppendLine();

        var r = summary.Readable;
        md.AppendLine("### Readable or not").AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"Labels read: {r.TruePositive}; labels reported unreadable or failed: {r.FalseNegative}; no-label photos rejected: {r.TrueNegative}; no-label photos read as a label: {r.FalsePositive}.").AppendLine();

        md.AppendLine("### Outcomes").AppendLine();
        md.AppendLine(summary.Outcomes.Count == 0 ? "None." : string.Join(", ", summary.Outcomes.Select(o => $"{o.Key}: {o.Value}"))).AppendLine();

        if (regressions is not null || baselineNote is not null)
        {
            md.AppendLine("### Against the baseline").AppendLine();
            if (baselineNote is not null)
            {
                md.AppendLine(baselineNote).AppendLine();
            }

            if (regressions is not null)
            {
                md.AppendLine(regressions.Count == 0 ? "No regression." : "**Regressions:**");
                foreach (var regression in regressions)
                {
                    md.Append("- ").AppendLine(regression);
                }

                md.AppendLine();
            }
        }

        var mistakes = summary.CaseScores
            .SelectMany(c => c.Cells.Where(x => x.Result != CellResult.Correct).Select(x => (c.Id, Cell: x)))
            .ToList();
        var wrongReadable = summary.CaseScores.Where(c => c.ExpectedReadable != (c.ActualReadable == true)).ToList();
        if (mistakes.Count > 0 || wrongReadable.Count > 0)
        {
            md.AppendLine("### Mistakes").AppendLine();
            foreach (var c in wrongReadable)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"- {c.Id}: expected {(c.ExpectedReadable ? "a label" : "no label")}, got {c.Outcome}{(c.ActualReadable is { } a ? $" (readable: {a.ToString().ToLowerInvariant()})" : "")}.");
            }

            md.AppendLine().AppendLine("| Photo | Column | Field | Expected | Read | Result | Flagged |");
            md.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (var (id, cell) in mistakes.Take(MaxMistakes))
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"| {id} | {cell.Column?.ToString() ?? ""} | {cell.Field} | {Cell(cell.Expected)} | {Cell(cell.Actual)} | {cell.Result} | {(cell.Flagged ? "yes" : "")} |");
            }

            if (mistakes.Count > MaxMistakes)
            {
                md.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"…and {mistakes.Count - MaxMistakes} more in the results file.");
            }
        }

        return md.ToString();
    }

    private static string Cell(string? value) => value is null ? "null" : value.Replace("|", "\\|", StringComparison.Ordinal);
}
