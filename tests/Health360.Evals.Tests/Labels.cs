using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.Evals.LabelOcr;

namespace Health360.Evals.Tests;

/// <summary>A cereal label whose columns agree (30 g serving, 120 kcal; 400 kcal per 100 g), and helpers around it.</summary>
public static class Labels
{
    public static LabelOcrOutput Cereal(double servingKcal = 120, double? servingSize = 30, string? servingUnit = "g", double per100Fat = 5) => new(
        true,
        "Oat Crunch",
        "3/4 cup (30g)",
        servingSize,
        servingSize is null ? null : servingUnit,
        new LabelOcrValues(servingKcal, null, 3, 24, 1.5, 3, null, null, null),
        new LabelOcrValues(400, null, 10, 80, per100Fat, 10, null, null, null),
        "g",
        ["Wheat", "Milk"]);

    public static LabelOcrOutput NoLabel() => new(false, null, null, null, null, null, null, null, []);

    public static EvalCase Case(string id, LabelOcrOutput? expected, bool verified = true, string? sha = null) =>
        new(id, EvalSet.PhotoPath(id), sha ?? new string('a', 64), "us", null, verified, null, expected);

    public static EvalCaseResult Result(string id, LabelOcrOutput? reading, string outcome = "Ok", string? sha = null) => new(
        id,
        sha ?? new string('a', 64),
        outcome,
        "claude-opus-5-5",
        1000,
        200,
        1.5,
        reading,
        reading is { Readable: true } ? LabelChecks.Check(reading.ToReading()) : []);
}
