using System.Globalization;
using Health360.Domain.Nutrition;
using Health360.Domain.Units;

namespace Health360.UI.Components;

/// <summary>Names and text for the vitamins and minerals panel (<see cref="MicronutrientPanel"/>).</summary>
public static class MicronutrientDisplay
{
    /// <summary>The nutrient's name as a label shows it.</summary>
    public static string Name(Nutrient nutrient)
    {
        ArgumentNullException.ThrowIfNull(nutrient);
        return nutrient.Code switch
        {
            "sodium" => "Sodium",
            "potassium" => "Potassium",
            "calcium" => "Calcium",
            "iron" => "Iron",
            "vitamin_a" => "Vitamin A",
            "vitamin_c" => "Vitamin C",
            "vitamin_d" => "Vitamin D",
            "vitamin_e" => "Vitamin E",
            "vitamin_k" => "Vitamin K",
            "thiamin" => "Thiamin (B1)",
            "riboflavin" => "Riboflavin (B2)",
            "niacin" => "Niacin (B3)",
            "vitamin_b6" => "Vitamin B6",
            "folate" => "Folate",
            "vitamin_b12" => "Vitamin B12",
            "biotin" => "Biotin",
            "pantothenic_acid" => "Pantothenic acid",
            "choline" => "Choline",
            "phosphorus" => "Phosphorus",
            "iodine" => "Iodine",
            "magnesium" => "Magnesium",
            "zinc" => "Zinc",
            "selenium" => "Selenium",
            "copper" => "Copper",
            "manganese" => "Manganese",
            "molybdenum" => "Molybdenum",
            _ => nutrient.Code,
        };
    }

    /// <summary>
    /// An amount in the nutrient's unit, with two decimals below 1, one below 10 and none above, trailing zeros
    /// dropped ("0.89 mg", "2.4 µg", "1,500 mg"); a positive amount below that is "&lt;0.01 mg".
    /// </summary>
    public static string Amount(Nutrient nutrient, double value)
    {
        var magnitude = Math.Abs(value);
        // A listed trace amount isn't shown as 0, which would read like a nutrient no entry listed.
        if (value > 0 && Rounding.RoundTo(value, 2) == 0)
        {
            return "<" + Amount(nutrient, 0.01, 2);
        }

        return Amount(nutrient, value, magnitude < 1 ? 2 : magnitude < 10 ? 1 : 0);
    }

    private static string Amount(Nutrient nutrient, double value, int decimals)
    {
        ArgumentNullException.ThrowIfNull(nutrient);
        var number = Rounding.RoundTo(value, decimals).ToString("#,0.###", CultureInfo.InvariantCulture);
        var unit = nutrient.Unit switch
        {
            NutrientUnit.Microgram => "µg",
            NutrientUnit.Milligram => "mg",
            NutrientUnit.Gram => "g",
            _ => "kcal",
        };
        return $"{number} {unit}";
    }

    /// <summary>A share of the recommended intake as a whole percentage ("48%").</summary>
    public static string Percent(double share) =>
        Rounding.RoundTo(share * 100, 0).ToString("#,0", CultureInfo.InvariantCulture) + "%";

    /// <summary>The group as the tables name it, for the line under the panel ("males 19–30", "children 4–8").</summary>
    public static string Group(DriGroup group) => group switch
    {
        DriGroup.Children1To3 => "children 1–3",
        DriGroup.Children4To8 => "children 4–8",
        DriGroup.Males9To13 => "males 9–13",
        DriGroup.Males14To18 => "males 14–18",
        DriGroup.Males19To30 => "males 19–30",
        DriGroup.Males31To50 => "males 31–50",
        DriGroup.Males51To70 => "males 51–70",
        DriGroup.MalesOver70 => "males over 70",
        DriGroup.Females9To13 => "females 9–13",
        DriGroup.Females14To18 => "females 14–18",
        DriGroup.Females19To30 => "females 19–30",
        DriGroup.Females31To50 => "females 31–50",
        DriGroup.Females51To70 => "females 51–70",
        DriGroup.FemalesOver70 => "females over 70",
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown DRI group"),
    };

    /// <summary>The recommended intake with its kind ("18 mg RDA", "120 µg AI").</summary>
    public static string Recommended(NutrientDri dri)
    {
        ArgumentNullException.ThrowIfNull(dri);
        return $"{Amount(dri.Nutrient, dri.Recommended)} {(dri.Kind == DriKind.Rda ? "RDA" : "AI")}";
    }

    /// <summary>The logged amount, "at least" when it is a lower bound, or "not listed" when no entry recorded it.</summary>
    public static string Logged(NutrientCoverage line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Amount is not { } amount) return "not listed";
        return $"{(line.IsLowerBound ? "at least " : "")}{Amount(line.Nutrient, amount)}";
    }

    /// <summary>The share of the recommended intake, "at least" when it is a lower bound, or a dash when unknown.</summary>
    public static string Share(NutrientCoverage line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.ShareOfRecommended is not { } share) return "–";
        return $"{(line.IsLowerBound ? "at least " : "")}{Percent(share)}";
    }

    /// <summary>The sentence for a total above its upper value.</summary>
    public static string Above(NutrientCoverage line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var upper = line.Dri.Upper!;
        var name = Name(line.Nutrient);
        var limit = Amount(line.Nutrient, upper.Amount);
        // The check uses stored values, so a total just above the limit can round to it; show up to three decimals to
        // tell them apart (2,300.4 mg above 2,300 mg).
        var amount = line.Amount!.Value;
        var shown = Amount(line.Nutrient, amount);
        for (var decimals = 1; shown == limit && decimals <= 3; decimals++)
        {
            shown = Amount(line.Nutrient, amount, decimals);
        }

        var logged = $"{(line.IsLowerBound ? "at least " : "")}{shown}";
        return upper.Kind == DriUpperKind.Cdrr
            ? $"{name}: {logged}, above {limit}. The National Academies advise reducing intake above this level (chronic disease risk reduction intake)."
            : $"{name}: {logged}, above the tolerable upper intake level of {limit}.";
    }
}
