using Health360.Domain.Nutrition;
using Health360.UI.Components;

namespace Health360.UI.Tests.Components;

public class MicronutrientDisplayTests
{
    private static NutrientCoverage Sodium(double amount) =>
        MicronutrientCoverage.Compute(new NutrientTotal(NutrientAmounts.Create((Nutrient.Sodium, amount)), new HashSet<string>()), DriGroup.Males19To30)
            .Single(l => ReferenceEquals(l.Nutrient, Nutrient.Sodium));

    [Theory]
    [InlineData(0.89, "0.89 mg")]
    [InlineData(2.45, "2.5 mg")]
    [InlineData(1500, "1,500 mg")]
    [InlineData(2300.4, "2,300 mg")]
    [InlineData(0.004, "<0.01 mg")]
    [InlineData(0, "0 mg")]
    public void Amounts_are_rounded_by_size(double value, string expected) =>
        Assert.Equal(expected, MicronutrientDisplay.Amount(Nutrient.Sodium, value));

    [Theory]
    [InlineData(2600, "Sodium: 2,600 mg, above 2,300 mg.")]
    // Above the CDRR by less than the rounding: more decimals, so the warning doesn't read "2,300 mg, above 2,300 mg".
    [InlineData(2300.4, "Sodium: 2,300.4 mg, above 2,300 mg.")]
    [InlineData(2300.04, "Sodium: 2,300.04 mg, above 2,300 mg.")]
    public void A_warning_shows_the_amount_apart_from_the_limit(double amount, string expected)
    {
        var line = Sodium(amount);
        Assert.Equal(UpperStatus.Above, line.Upper);
        Assert.StartsWith(expected, MicronutrientDisplay.Above(line), StringComparison.Ordinal);
    }
}
