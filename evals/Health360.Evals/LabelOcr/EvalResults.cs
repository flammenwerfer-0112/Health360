using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;

namespace Health360.Evals.LabelOcr;

/// <summary>
/// What one run returned for each photo, kept whole so a run can be scored again (after a corrected expected value,
/// or as the baseline of a later run) without calling the API again.
/// </summary>
public sealed record EvalResults(int Version, DateTimeOffset StartedAt, string? RequestedModel, IReadOnlyList<EvalCaseResult> Cases);

/// <param name="Id">The case.</param>
/// <param name="PhotoSha256">The photo that was sent, so a result is never scored against another photo's values.</param>
/// <param name="Outcome">The <c>ClaudeOutcome</c>, such as <c>Ok</c> or <c>Invalid</c>.</param>
/// <param name="Model">The model that answered, after any server-side fallback.</param>
/// <param name="InputTokens">Input tokens billed, repair round included.</param>
/// <param name="OutputTokens">Output tokens billed, repair round included.</param>
/// <param name="Seconds">How long the read took.</param>
/// <param name="Reading">The validated reading when <paramref name="Outcome"/> is <c>Ok</c>.</param>
/// <param name="Issues">The label checks' findings on the reading, as the confirm screen gets them.</param>
public sealed record EvalCaseResult(
    string Id,
    string PhotoSha256,
    string Outcome,
    string? Model,
    long InputTokens,
    long OutputTokens,
    double Seconds,
    LabelOcrOutput? Reading,
    IReadOnlyList<LabelIssue> Issues);
