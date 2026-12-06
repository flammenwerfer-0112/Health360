using Health360.Domain.Nutrition;
using Health360.Evals.LabelOcr;

namespace Health360.Evals.Tests;

public sealed class ScoringTests
{
    private static FieldScore Field(EvalSummary summary, string name) => summary.Fields.Single(f => f.Field == name);

    [Fact]
    public void A_perfect_reading_is_exact_on_every_field()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.Cereal())]);

        Assert.Equal(1, summary.Cases);
        Assert.All(summary.Fields, f => Assert.Equal(f.Cells, f.Correct));
        Assert.Equal(1, summary.HeadlineCorrectCases);
        Assert.Equal(new ReadableScore(1, 0, 0, 0), summary.Readable);
        Assert.Equal(0, summary.Flags.Misreads);
        Assert.Equal(1000, summary.InputTokens);
    }

    [Fact]
    public void Nutrients_count_one_value_per_column_and_a_null_the_label_lacks_is_exact()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.Cereal())]);

        // Both columns: kcal printed in each; kJ printed in neither, and null in the reading too.
        Assert.Equal(new FieldScore("energyKcal", 2, 2, 0, 0, 0), Field(summary, "energyKcal"));
        Assert.Equal(new FieldScore("energyKj", 2, 2, 0, 0, 0), Field(summary, "energyKj"));
        Assert.Equal(new FieldScore("servingSize", 1, 1, 0, 0, 0), Field(summary, "servingSize"));
    }

    [Fact]
    public void A_misread_that_breaks_the_label_arithmetic_is_wrong_and_flagged()
    {
        // 210 kcal per serving can't come from 3 g protein, 24 g carbs and 1.5 g fat, or match 400 kcal per 100 g.
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.Cereal(servingKcal: 210))]);

        Assert.Equal(new FieldScore("energyKcal", 2, 1, 1, 0, 0), Field(summary, "energyKcal"));
        var cell = summary.CaseScores.Single().Cells.Single(c => c.Result != CellResult.Correct);
        Assert.Equal(LabelColumn.PerServing, cell.Column);
        Assert.Equal("120", cell.Expected);
        Assert.Equal("210", cell.Actual);
        Assert.True(cell.Flagged);
        Assert.Equal(1, summary.Flags.Misreads);
        Assert.Equal(1, summary.Flags.FlaggedMisreads);
        Assert.Equal(0, summary.HeadlineCorrectCases);
    }

    [Fact]
    public void Flag_precision_counts_correct_values_the_checks_doubted()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.Cereal(servingKcal: 210))]);

        // The energy check names every value it rests on, so correct macros are flagged alongside the misread kcal.
        Assert.True(summary.Flags.Flagged > summary.Flags.FlaggedMisreads);
        Assert.Equal(1.0, summary.Flags.Recall);
        Assert.True(summary.Flags.Precision < 1);
    }

    [Fact]
    public void A_null_where_the_label_prints_a_value_is_missed_and_a_value_where_it_prints_none_is_hallucinated()
    {
        var expected = Labels.Cereal() with { PerServing = Labels.Cereal().PerServing! with { EnergyKj = 500 } };
        var reading = Labels.Cereal(servingSize: null) with { Per100 = Labels.Cereal().Per100! with { Alcohol = 0 } };

        var summary = Scoring.Score([Labels.Case("a", expected)], [Labels.Result("a", reading)]);

        Assert.Equal(new FieldScore("servingSize", 1, 0, 0, 1, 0), Field(summary, "servingSize"));
        Assert.Equal(new FieldScore("energyKj", 2, 1, 0, 1, 0), Field(summary, "energyKj"));
        Assert.Equal(new FieldScore("alcohol", 2, 1, 0, 0, 1), Field(summary, "alcohol"));
        Assert.Equal(1, summary.Flags.Misreads);
    }

    [Fact]
    public void A_serving_in_the_wrong_unit_is_wrong()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.Cereal(servingUnit: "ml"))]);

        Assert.Equal(1, Field(summary, "servingSize").Wrong);
    }

    [Fact]
    public void Serving_text_ignores_case_and_spacing_and_allergens_ignore_order()
    {
        var reading = Labels.Cereal() with { ServingSizeText = " 3/4  Cup (30 g) ", Allergens = ["milk", "WHEAT"] };

        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", reading)]);

        Assert.Equal(1, Field(summary, "servingSizeText").Correct);
        Assert.Equal(1, Field(summary, "allergens").Correct);
    }

    [Fact]
    public void A_failed_call_misses_every_printed_value()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", null, outcome: "Invalid")]);

        Assert.Equal(new FieldScore("energyKcal", 2, 0, 0, 2, 0), Field(summary, "energyKcal"));
        Assert.Equal(new ReadableScore(0, 1, 0, 0), summary.Readable);
        Assert.Equal(1, summary.Outcomes["Invalid"]);
    }

    [Fact]
    public void A_label_read_as_unreadable_misses_every_value()
    {
        var summary = Scoring.Score([Labels.Case("a", Labels.Cereal())], [Labels.Result("a", Labels.NoLabel())]);

        Assert.Equal(2, Field(summary, "protein").Missed);
        Assert.Equal(new ReadableScore(0, 1, 0, 0), summary.Readable);
    }

    [Fact]
    public void Photos_without_a_label_are_scored_on_being_rejected_only()
    {
        var summary = Scoring.Score(
            [Labels.Case("none", Labels.NoLabel()), Labels.Case("fooled", Labels.NoLabel())],
            [Labels.Result("none", Labels.NoLabel()), Labels.Result("fooled", Labels.Cereal())]);

        Assert.Equal(new ReadableScore(0, 0, 1, 1), summary.Readable);
        Assert.All(summary.Fields, f => Assert.Equal(0, f.Cells));
        Assert.Equal(1, summary.HeadlineCorrectCases);
    }

    [Fact]
    public void Unverified_cases_and_results_for_another_photo_are_left_out()
    {
        var summary = Scoring.Score(
            [Labels.Case("draft", Labels.Cereal(), verified: false), Labels.Case("replaced", Labels.Cereal()), Labels.Case("not-run", Labels.Cereal())],
            [Labels.Result("draft", Labels.Cereal()), Labels.Result("replaced", Labels.Cereal(), sha: new string('b', 64))]);

        Assert.Equal(0, summary.Cases);
    }

    [Fact]
    public void The_exit_criterion_needs_fifty_photos()
    {
        var cases = Enumerable.Range(0, 49).Select(i => Labels.Case($"c{i}", Labels.Cereal())).ToList();
        var results = cases.Select(c => Labels.Result(c.Id, Labels.Cereal())).ToList();

        var failures = Scoring.ExitCriterionFailures(Scoring.Score(cases, results));

        Assert.Single(failures);
        Assert.Contains("49 verified photos with a label", failures[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Photos_without_a_label_do_not_count_toward_the_fifty()
    {
        var cases = Enumerable.Range(0, 49).Select(i => Labels.Case($"c{i}", Labels.Cereal()))
            .Append(Labels.Case("front", Labels.NoLabel())).ToList();
        var results = cases.Select(c => Labels.Result(c.Id, c.Expected)).ToList();

        Assert.Contains("49 verified photos with a label", Assert.Single(Scoring.ExitCriterionFailures(Scoring.Score(cases, results))), StringComparison.Ordinal);
    }

    [Fact]
    public void The_exit_criterion_needs_ninety_percent_on_each_headline_value()
    {
        var cases = Enumerable.Range(0, 50).Select(i => Labels.Case($"c{i}", Labels.Cereal())).ToList();
        // Per-100 fat misread on 5 photos: 95 of 100 fat values exact. Serving kcal misread on 11: 89 of 100.
        var results = cases.Select((c, i) => Labels.Result(c.Id, Labels.Cereal(servingKcal: i < 11 ? 210 : 120, per100Fat: i < 5 ? 6 : 5))).ToList();

        var summary = Scoring.Score(cases, results);
        var failures = Scoring.ExitCriterionFailures(summary);

        Assert.Equal(0.95, summary.Headline.Single(f => f.Field == "fat").Accuracy);
        Assert.Equal(["energyKcal: 89.0% exact, below 90.0%."], failures);
    }

    [Fact]
    public void Fifty_exact_photos_meet_the_exit_criterion()
    {
        var cases = Enumerable.Range(0, 50).Select(i => Labels.Case($"c{i}", Labels.Cereal())).ToList();

        Assert.Empty(Scoring.ExitCriterionFailures(Scoring.Score(cases, cases.Select(c => Labels.Result(c.Id, Labels.Cereal())))));
    }

    [Fact]
    public void A_drop_beyond_the_allowed_noise_is_a_regression()
    {
        var cases = Enumerable.Range(0, 20).Select(i => Labels.Case($"c{i}", Labels.Cereal())).ToList();
        var baseline = Scoring.Score(cases, cases.Select(c => Labels.Result(c.Id, Labels.Cereal())));
        // One misread per-100 fat: 39 of 40 values, 2.5 points down.
        var current = Scoring.Score(cases, cases.Select((c, i) => Labels.Result(c.Id, Labels.Cereal(per100Fat: i == 0 ? 6 : 5))));

        Assert.Empty(Scoring.Regressions(current, baseline, maxDropPoints: 3));
        Assert.Equal(["fat: 97.5% exact, down from 100.0%."], Scoring.Regressions(current, baseline, maxDropPoints: 2));
    }

    [Fact]
    public void A_drop_of_exactly_the_allowance_is_not_a_regression()
    {
        // 13 of 50 serving sizes exact before, 12 of 50 now: exactly 2 points.
        var cases = Enumerable.Range(0, 50).Select(i => Labels.Case($"c{i}", Labels.Cereal())).ToList();
        var baseline = Scoring.Score(cases, cases.Select((c, i) => Labels.Result(c.Id, Labels.Cereal(servingUnit: i < 13 ? "g" : "ml"))));
        var current = Scoring.Score(cases, cases.Select((c, i) => Labels.Result(c.Id, Labels.Cereal(servingUnit: i < 12 ? "g" : "ml"))));

        Assert.Empty(Scoring.Regressions(current, baseline, maxDropPoints: 2));
        Assert.Single(Scoring.Regressions(current, baseline, maxDropPoints: 1.9));
    }

    [Fact]
    public void More_hallucinated_values_is_a_regression()
    {
        var cases = new[] { Labels.Case("a", Labels.Cereal()) };
        var baseline = Scoring.Score(cases, [Labels.Result("a", Labels.Cereal())]);
        var guessed = Labels.Cereal() with { Per100 = Labels.Cereal().Per100! with { EnergyKj = 1674 } };
        var current = Scoring.Score(cases, [Labels.Result("a", guessed)]);

        Assert.Contains(Scoring.Regressions(current, baseline, 0), r => r.StartsWith("Hallucinated values", StringComparison.Ordinal));
    }
}
