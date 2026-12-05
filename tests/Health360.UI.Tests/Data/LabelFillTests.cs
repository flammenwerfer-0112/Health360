using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.UI.Data;

namespace Health360.UI.Tests.Data;

/// <summary>Which label columns the New food form can take, and how each one fills it.</summary>
public sealed class LabelFillTests
{
    private static readonly LabelOcrValues Column = new(120, null, 3, 24, 1.5, null, null, null, null);

    private static LabelOcrOutput Reading(string? servingUnit = "g", double? serving = 30, LabelOcrValues? per100 = null, string? per100Unit = null) =>
        new(true, "  Oat Crunch ", "3/4 cup (30g)", serving, servingUnit, Column, per100, per100Unit, []);

    [Fact]
    public void Per_100_comes_first_and_a_column_without_a_known_unit_is_not_offered()
    {
        Assert.Equal([LabelColumn.Per100, LabelColumn.PerServing], LabelFill.Columns(Reading(per100: Column, per100Unit: "g")));
        Assert.Equal([LabelColumn.PerServing], LabelFill.Columns(Reading()));
        Assert.Empty(LabelFill.Columns(Reading(servingUnit: null, serving: null)));
        // No metric serving, but a per-100 ml column: the per-serving one is offered for the member to give its amount.
        Assert.Equal([LabelColumn.Per100, LabelColumn.PerServing], LabelFill.Columns(Reading(servingUnit: null, serving: null, per100: Column, per100Unit: "ml")));
    }

    [Fact]
    public void Per_100_offers_the_serving_only_in_the_same_unit()
    {
        var grams = LabelFill.From(Reading(per100: Column, per100Unit: "g"), [], LabelColumn.Per100);
        Assert.Equal(("Oat Crunch", "g", 100.0, 30.0), (grams.Name, grams.Basis, grams.Per!.Value, grams.Serving!.Value));

        // A syrup: 30 g a serving, values per 100 ml. Without its density the serving isn't a volume.
        var syrup = LabelFill.From(Reading(per100: Column, per100Unit: "ml"), [], LabelColumn.Per100);
        Assert.Equal(("ml", (double?)null), (syrup.Basis, syrup.Serving));
    }

    [Fact]
    public void Per_serving_is_for_the_serving_amount_in_its_own_unit_and_without_one_the_amount_is_suspect()
    {
        var syrup = LabelFill.From(Reading(per100: Column, per100Unit: "ml"), [], LabelColumn.PerServing);
        Assert.Equal(("g", 30.0, 30.0, 120.0), (syrup.Basis, syrup.Per!.Value, syrup.Serving!.Value, syrup.Kcal!.Value));
        Assert.Empty(syrup.Suspect);

        var unknown = LabelFill.From(Reading(servingUnit: null, serving: null, per100: Column, per100Unit: "ml"), [], LabelColumn.PerServing);
        Assert.Equal(("ml", (double?)null), (unknown.Basis, unknown.Per));
        Assert.Equal([LabelFormField.Per], unknown.Suspect);
    }

    [Fact]
    public void Only_issues_about_the_chosen_column_or_both_mark_its_fields()
    {
        IReadOnlyList<LabelIssue> issues =
        [
            new(LabelIssueKind.KilojoulesDoNotMatchKilocalories, LabelColumn.PerServing, [LabelField.EnergyKcal, LabelField.EnergyKj]),
            new(LabelIssueKind.MacrosExceedWeight, LabelColumn.Per100, [LabelField.Protein]),
            new(LabelIssueKind.ColumnsDisagree, null, [LabelField.Fat, LabelField.ServingSize, LabelField.Fiber]),
        ];
        var reading = Reading(per100: Column, per100Unit: "g");

        var perServing = LabelFill.From(reading, issues, LabelColumn.PerServing);
        Assert.Equal(new HashSet<LabelFormField> { LabelFormField.Energy, LabelFormField.Fat, LabelFormField.Per }, perServing.Suspect);

        var per100 = LabelFill.From(reading, issues, LabelColumn.Per100);
        Assert.Equal(new HashSet<LabelFormField> { LabelFormField.Protein, LabelFormField.Fat, LabelFormField.Serving }, per100.Suspect);
    }

    [Fact]
    public void A_column_the_form_cannot_take_is_refused() =>
        Assert.Throws<ArgumentException>(() => LabelFill.From(Reading(), [], LabelColumn.Per100));
}
