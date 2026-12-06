using Health360.Domain.Nutrition;
using static Health360.Domain.Tests.Properties;

namespace Health360.Domain.Tests.Nutrition;

/// <summary>A food log total against the Dietary Reference Intakes (docs/calculations.md, "Micronutrient panel").</summary>
public class MicronutrientCoverageTests
{
    private static NutrientCoverage Line(IReadOnlyList<NutrientCoverage> lines, Nutrient nutrient) =>
        lines.Single(l => ReferenceEquals(l.Nutrient, nutrient));

    private static NutrientTotal Total(IReadOnlySet<string>? incomplete, params (Nutrient, double)[] amounts) =>
        new(NutrientAmounts.Create(amounts), incomplete ?? new HashSet<string>());

    [Fact]
    public void A_known_amount_is_a_share_of_the_recommended_intake()
    {
        // Woman 31–50: iron RDA 18 mg; 9 mg is half.
        var lines = MicronutrientCoverage.Compute(Total(null, (Nutrient.Iron, 9)), DriGroup.Females31To50);

        var iron = Line(lines, Nutrient.Iron);
        Assert.Equal(9, iron.Amount);
        Assert.True(Close(iron.ShareOfRecommended!.Value, 0.5));
        Assert.False(iron.IsLowerBound);
        Assert.Equal(UpperStatus.AtOrBelow, iron.Upper);
        Assert.Equal(DietaryReferenceIntakes.Nutrients.Count, lines.Count);
    }

    [Fact]
    public void A_nutrient_no_entry_recorded_is_unknown_not_zero()
    {
        var lines = MicronutrientCoverage.Compute(Total(null, (Nutrient.Iron, 9)), DriGroup.Females31To50);

        var calcium = Line(lines, Nutrient.Calcium);
        Assert.Null(calcium.Amount);
        Assert.Null(calcium.ShareOfRecommended);
        Assert.False(calcium.IsLowerBound);
        Assert.Equal(UpperStatus.Unknown, calcium.Upper);
        Assert.Equal(UpperStatus.None, Line(lines, Nutrient.VitaminK).Upper);
    }

    [Fact]
    public void A_total_some_entries_did_not_list_is_a_lower_bound()
    {
        var lines = MicronutrientCoverage.Compute(
            Total(new HashSet<string> { "calcium" }, (Nutrient.Calcium, 400)), DriGroup.Males19To30);

        var calcium = Line(lines, Nutrient.Calcium);
        Assert.True(calcium.IsLowerBound);
        Assert.True(Close(calcium.ShareOfRecommended!.Value, 0.4));
    }

    [Fact]
    public void A_total_above_a_total_intake_UL_is_flagged_and_one_at_it_is_not()
    {
        // Man 19–30: zinc UL 40 mg, sodium CDRR 2,300 mg.
        var lines = MicronutrientCoverage.Compute(
            Total(null, (Nutrient.Zinc, 40), (Nutrient.Sodium, 2300.5), (Nutrient.Selenium, 401)), DriGroup.Males19To30);

        Assert.Equal(UpperStatus.AtOrBelow, Line(lines, Nutrient.Zinc).Upper);
        Assert.Equal(UpperStatus.Above, Line(lines, Nutrient.Sodium).Upper);
        Assert.Equal(UpperStatus.Above, Line(lines, Nutrient.Selenium).Upper);
    }

    [Fact]
    public void A_lower_bound_above_the_UL_is_above_it()
    {
        var lines = MicronutrientCoverage.Compute(
            Total(new HashSet<string> { "sodium" }, (Nutrient.Sodium, 3000)), DriGroup.Females19To30);

        var sodium = Line(lines, Nutrient.Sodium);
        Assert.True(sodium.IsLowerBound);
        Assert.Equal(UpperStatus.Above, sodium.Upper);
    }

    [Fact]
    public void ULs_for_supplemental_or_preformed_forms_are_not_compared_with_food()
    {
        // Far above each UL, but a food total can't tell synthetic or preformed forms apart.
        var lines = MicronutrientCoverage.Compute(
            Total(null, (Nutrient.Magnesium, 900), (Nutrient.Folate, 5000), (Nutrient.Niacin, 100), (Nutrient.VitaminE, 2000),
                (Nutrient.VitaminA, 10000)),
            DriGroup.Males19To30);

        foreach (var nutrient in new[] { Nutrient.Magnesium, Nutrient.Folate, Nutrient.Niacin, Nutrient.VitaminE, Nutrient.VitaminA })
        {
            Assert.Equal(UpperStatus.NotComparable, Line(lines, nutrient).Upper);
        }
    }

    [Fact]
    public void A_daily_average_divides_by_the_logged_days_and_keeps_lower_bounds()
    {
        var week = Total(new HashSet<string> { "iron" }, (Nutrient.Iron, 63), (Nutrient.Calcium, 3500));

        var average = MicronutrientCoverage.DailyAverage(week, 5);

        Assert.True(Close(average.Amounts[Nutrient.Iron]!.Value, 12.6));
        Assert.True(Close(average.Amounts[Nutrient.Calcium]!.Value, 700));
        Assert.Contains("iron", average.Incomplete);
        Assert.Same(week, MicronutrientCoverage.DailyAverage(week, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => MicronutrientCoverage.DailyAverage(week, 0));
    }
}
