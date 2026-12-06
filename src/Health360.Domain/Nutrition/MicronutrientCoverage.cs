namespace Health360.Domain.Nutrition;

/// <summary>How a nutrient's total compares with its upper value.</summary>
public enum UpperStatus
{
    /// <summary>The reports set no upper value for this nutrient and group.</summary>
    None,

    /// <summary>
    /// There is an upper value, but it applies only to supplemental, synthetic or preformed forms that a food log
    /// total can't separate (<see cref="DriUpper.AppliesToFoodTotal"/>), so it isn't checked.
    /// </summary>
    NotComparable,

    /// <summary>No entry recorded the nutrient, so there is nothing to compare.</summary>
    Unknown,

    /// <summary>The total is at or below the upper value. When the total is a lower bound, the real intake may still be above it.</summary>
    AtOrBelow,

    /// <summary>The total is above the upper value. A lower-bound total above it is above it whatever the missing values.</summary>
    Above,
}

/// <summary>
/// One nutrient's total against its reference values. <see cref="Amount"/> is null when no entry recorded the nutrient
/// (unknown, not zero); <see cref="IsLowerBound"/> marks a total some entries didn't contribute to.
/// <see cref="ShareOfRecommended"/> is amount ÷ recommended intake (1 = 100%), null when the amount is unknown.
/// </summary>
public sealed record NutrientCoverage(NutrientDri Dri, double? Amount, bool IsLowerBound, double? ShareOfRecommended, UpperStatus Upper)
{
    public Nutrient Nutrient => Dri.Nutrient;
}

/// <summary>
/// A food log total (a day's, or the daily average of several days) against the Dietary Reference Intakes for a
/// group (docs/calculations.md, Dietary Reference Intakes). The comparison is a wellness guide, not an assessment:
/// the reports intend RDAs and AIs as goals for usual intake over time, and the log holds only what was logged.
/// </summary>
public static class MicronutrientCoverage
{
    /// <summary>
    /// Every nutrient with reference values (<see cref="DietaryReferenceIntakes.Nutrients"/>), in display order,
    /// compared with <paramref name="total"/>. Amounts are compared as stored, never rounded.
    /// </summary>
    public static IReadOnlyList<NutrientCoverage> Compute(NutrientTotal total, DriGroup group)
    {
        ArgumentNullException.ThrowIfNull(total);
        return [.. DietaryReferenceIntakes.For(group).Select(dri => Compare(dri, total))];
    }

    /// <summary>
    /// The daily average of <paramref name="total"/>, the sum of the entries of <paramref name="loggedDays"/> days on
    /// which something was logged: each amount ÷ the days, with lower bounds kept. Days with nothing logged are left
    /// out, since an empty day is more likely unlogged than a day of eating nothing.
    /// </summary>
    public static NutrientTotal DailyAverage(NutrientTotal total, int loggedDays)
    {
        ArgumentNullException.ThrowIfNull(total);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(loggedDays);
        return loggedDays == 1 ? total : total.DividedBy(loggedDays);
    }

    private static NutrientCoverage Compare(NutrientDri dri, NutrientTotal total)
    {
        var amount = total.Amounts[dri.Nutrient];
        var lowerBound = amount is not null && total.Incomplete.Contains(dri.Nutrient.Code);
        var share = amount / dri.Recommended;
        var upper = dri.Upper switch
        {
            null => UpperStatus.None,
            { AppliesToFoodTotal: false } => UpperStatus.NotComparable,
            _ when amount is null => UpperStatus.Unknown,
            { Amount: var limit } => amount > limit ? UpperStatus.Above : UpperStatus.AtOrBelow,
        };
        return new NutrientCoverage(dri, amount, lowerBound, share, upper);
    }
}
