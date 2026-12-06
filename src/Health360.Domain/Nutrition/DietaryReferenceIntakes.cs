using Health360.Domain.Physiology;

namespace Health360.Domain.Nutrition;

/// <summary>
/// A Dietary Reference Intake life-stage group the app can look values up for: children 1–3 and 4–8 years, then
/// males and females 9–13, 14–18, 19–30, 31–50, 51–70 and over 70. Infants, pregnancy and lactation have their own
/// values in the reports, but the profile records none of those, so they are not offered.
/// </summary>
public enum DriGroup
{
    Children1To3,
    Children4To8,
    Males9To13,
    Males14To18,
    Males19To30,
    Males31To50,
    Males51To70,
    MalesOver70,
    Females9To13,
    Females14To18,
    Females19To30,
    Females31To50,
    Females51To70,
    FemalesOver70,
}

/// <summary>Which kind of recommended intake a value is.</summary>
public enum DriKind
{
    /// <summary>Recommended Dietary Allowance: meets the needs of nearly all (97–98%) healthy people in the group.</summary>
    Rda,

    /// <summary>Adequate Intake: set where the evidence couldn't support an RDA; how many it covers isn't known.</summary>
    Ai,
}

/// <summary>What an upper value is and what intake it applies to.</summary>
public enum DriUpperKind
{
    /// <summary>Tolerable Upper Intake Level for total intake from food, water and supplements.</summary>
    Ul,

    /// <summary>
    /// A UL that applies only to synthetic or supplemental forms (vitamin E, niacin, folate) or to a pharmacological
    /// agent (magnesium), not to the nutrient in ordinary food. A food log total can't be compared with it.
    /// </summary>
    UlSupplementalOnly,

    /// <summary>
    /// The vitamin A UL, which applies to preformed vitamin A (retinol) only. The app records vitamin A as retinol
    /// activity equivalents, which include provitamin A carotenoids, so a total can't be compared with it.
    /// </summary>
    UlPreformedVitaminAOnly,

    /// <summary>
    /// Chronic Disease Risk Reduction Intake (sodium, 2019): intakes above it should be reduced. Not a UL, but a total
    /// can be compared with it.
    /// </summary>
    Cdrr,
}

/// <summary>An upper value for a nutrient and group, in the nutrient's own unit.</summary>
public sealed record DriUpper(double Amount, DriUpperKind Kind)
{
    /// <summary>Whether a total from logged food can be compared with this value.</summary>
    public bool AppliesToFoodTotal => Kind is DriUpperKind.Ul or DriUpperKind.Cdrr;
}

/// <summary>
/// One nutrient's reference values for one group, in the nutrient's own unit (<see cref="Nutrient.Unit"/>):
/// the recommended intake and its kind, and the upper value when the reports set one.
/// </summary>
public sealed record NutrientDri(Nutrient Nutrient, DriGroup Group, double Recommended, DriKind Kind, DriUpper? Upper);

/// <summary>
/// The Dietary Reference Intakes of the National Academies of Sciences, Engineering, and Medicine (Food and Nutrition
/// Board) for the vitamins and minerals in <see cref="Nutrient.All"/>, from the summary tables in Appendix J of
/// <i>Dietary Reference Intakes for Sodium and Potassium</i> (2019), which gather every DRI report then current:
/// https://www.ncbi.nlm.nih.gov/books/NBK545442/ (tables appJ_tab2, appJ_tab3, appJ_tab7, appJ_tab8 and appJ_tab9,
/// read 2026-12-06). docs/calculations.md (Dietary Reference Intakes) lists the reports, the conversions to the
/// app's units and what is left out. Values here are in each nutrient's unit: copper's µg values from the tables are
/// written in mg, and the choline and phosphorus ULs in g are written in mg.
/// </summary>
public static class DietaryReferenceIntakes
{
    // Every row lists the 14 groups in DriGroup order:
    //   children 1–3, 4–8 | males 9–13, 14–18, 19–30, 31–50, 51–70, >70 | females 9–13, 14–18, 19–30, 31–50, 51–70, >70
    private static readonly Row[] Rows =
    [
        // Vitamins: appJ_tab2 (RDA/AI) and appJ_tab8 (UL).
        new(Nutrient.VitaminA, DriKind.Rda,
            [300, 400, 600, 900, 900, 900, 900, 900, 600, 700, 700, 700, 700, 700],
            DriUpperKind.UlPreformedVitaminAOnly,
            [600, 900, 1700, 2800, 3000, 3000, 3000, 3000, 1700, 2800, 3000, 3000, 3000, 3000]),
        new(Nutrient.VitaminC, DriKind.Rda,
            [15, 25, 45, 75, 90, 90, 90, 90, 45, 65, 75, 75, 75, 75],
            DriUpperKind.Ul,
            [400, 650, 1200, 1800, 2000, 2000, 2000, 2000, 1200, 1800, 2000, 2000, 2000, 2000]),
        new(Nutrient.VitaminD, DriKind.Rda,
            [15, 15, 15, 15, 15, 15, 15, 20, 15, 15, 15, 15, 15, 20],
            DriUpperKind.Ul,
            [63, 75, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100]),
        new(Nutrient.VitaminE, DriKind.Rda,
            [6, 7, 11, 15, 15, 15, 15, 15, 11, 15, 15, 15, 15, 15],
            DriUpperKind.UlSupplementalOnly,
            [200, 300, 600, 800, 1000, 1000, 1000, 1000, 600, 800, 1000, 1000, 1000, 1000]),
        new(Nutrient.VitaminK, DriKind.Ai,
            [30, 55, 60, 75, 120, 120, 120, 120, 60, 75, 90, 90, 90, 90]),
        new(Nutrient.Thiamin, DriKind.Rda,
            [0.5, 0.6, 0.9, 1.2, 1.2, 1.2, 1.2, 1.2, 0.9, 1.0, 1.1, 1.1, 1.1, 1.1]),
        new(Nutrient.Riboflavin, DriKind.Rda,
            [0.5, 0.6, 0.9, 1.3, 1.3, 1.3, 1.3, 1.3, 0.9, 1.0, 1.1, 1.1, 1.1, 1.1]),
        new(Nutrient.Niacin, DriKind.Rda,
            [6, 8, 12, 16, 16, 16, 16, 16, 12, 14, 14, 14, 14, 14],
            DriUpperKind.UlSupplementalOnly,
            [10, 15, 20, 30, 35, 35, 35, 35, 20, 30, 35, 35, 35, 35]),
        new(Nutrient.VitaminB6, DriKind.Rda,
            [0.5, 0.6, 1.0, 1.3, 1.3, 1.3, 1.7, 1.7, 1.0, 1.2, 1.3, 1.3, 1.5, 1.5],
            DriUpperKind.Ul,
            [30, 40, 60, 80, 100, 100, 100, 100, 60, 80, 100, 100, 100, 100]),
        new(Nutrient.Folate, DriKind.Rda,
            [150, 200, 300, 400, 400, 400, 400, 400, 300, 400, 400, 400, 400, 400],
            DriUpperKind.UlSupplementalOnly,
            [300, 400, 600, 800, 1000, 1000, 1000, 1000, 600, 800, 1000, 1000, 1000, 1000]),
        new(Nutrient.VitaminB12, DriKind.Rda,
            [0.9, 1.2, 1.8, 2.4, 2.4, 2.4, 2.4, 2.4, 1.8, 2.4, 2.4, 2.4, 2.4, 2.4]),
        new(Nutrient.PantothenicAcid, DriKind.Ai,
            [2, 3, 4, 5, 5, 5, 5, 5, 4, 5, 5, 5, 5, 5]),
        new(Nutrient.Biotin, DriKind.Ai,
            [8, 12, 20, 25, 30, 30, 30, 30, 20, 25, 30, 30, 30, 30]),
        new(Nutrient.Choline, DriKind.Ai,
            [200, 250, 375, 550, 550, 550, 550, 550, 375, 400, 425, 425, 425, 425],
            DriUpperKind.Ul,
            // Table: g/d.
            [1000, 1000, 2000, 3000, 3500, 3500, 3500, 3500, 2000, 3000, 3500, 3500, 3500, 3500]),

        // Elements: appJ_tab3 (RDA/AI), appJ_tab9 (UL) and appJ_tab7 (sodium CDRR).
        new(Nutrient.Calcium, DriKind.Rda,
            [700, 1000, 1300, 1300, 1000, 1000, 1000, 1200, 1300, 1300, 1000, 1000, 1200, 1200],
            DriUpperKind.Ul,
            [2500, 2500, 3000, 3000, 2500, 2500, 2000, 2000, 3000, 3000, 2500, 2500, 2000, 2000]),
        new(Nutrient.Copper, DriKind.Rda,
            // Table: µg/d (340, 440, 700, 890, 900).
            [0.34, 0.44, 0.7, 0.89, 0.9, 0.9, 0.9, 0.9, 0.7, 0.89, 0.9, 0.9, 0.9, 0.9],
            DriUpperKind.Ul,
            // Table: µg/d (1,000, 3,000, 5,000, 8,000, 10,000).
            [1, 3, 5, 8, 10, 10, 10, 10, 5, 8, 10, 10, 10, 10]),
        new(Nutrient.Iodine, DriKind.Rda,
            [90, 90, 120, 150, 150, 150, 150, 150, 120, 150, 150, 150, 150, 150],
            DriUpperKind.Ul,
            [200, 300, 600, 900, 1100, 1100, 1100, 1100, 600, 900, 1100, 1100, 1100, 1100]),
        new(Nutrient.Iron, DriKind.Rda,
            [7, 10, 8, 11, 8, 8, 8, 8, 8, 15, 18, 18, 8, 8],
            DriUpperKind.Ul,
            [40, 40, 40, 45, 45, 45, 45, 45, 40, 45, 45, 45, 45, 45]),
        new(Nutrient.Magnesium, DriKind.Rda,
            [80, 130, 240, 410, 400, 420, 420, 420, 240, 360, 310, 320, 320, 320],
            DriUpperKind.UlSupplementalOnly,
            [65, 110, 350, 350, 350, 350, 350, 350, 350, 350, 350, 350, 350, 350]),
        new(Nutrient.Manganese, DriKind.Ai,
            [1.2, 1.5, 1.9, 2.2, 2.3, 2.3, 2.3, 2.3, 1.6, 1.6, 1.8, 1.8, 1.8, 1.8],
            DriUpperKind.Ul,
            [2, 3, 6, 9, 11, 11, 11, 11, 6, 9, 11, 11, 11, 11]),
        new(Nutrient.Molybdenum, DriKind.Rda,
            [17, 22, 34, 43, 45, 45, 45, 45, 34, 43, 45, 45, 45, 45],
            DriUpperKind.Ul,
            [300, 600, 1100, 1700, 2000, 2000, 2000, 2000, 1100, 1700, 2000, 2000, 2000, 2000]),
        new(Nutrient.Phosphorus, DriKind.Rda,
            [460, 500, 1250, 1250, 700, 700, 700, 700, 1250, 1250, 700, 700, 700, 700],
            DriUpperKind.Ul,
            // Table: g/d.
            [3000, 3000, 4000, 4000, 4000, 4000, 4000, 3000, 4000, 4000, 4000, 4000, 4000, 3000]),
        new(Nutrient.Selenium, DriKind.Rda,
            [20, 30, 40, 55, 55, 55, 55, 55, 40, 55, 55, 55, 55, 55],
            DriUpperKind.Ul,
            [90, 150, 280, 400, 400, 400, 400, 400, 280, 400, 400, 400, 400, 400]),
        new(Nutrient.Zinc, DriKind.Rda,
            [3, 5, 8, 11, 11, 11, 11, 11, 8, 9, 8, 8, 8, 8],
            DriUpperKind.Ul,
            [7, 12, 23, 34, 40, 40, 40, 40, 23, 34, 40, 40, 40, 40]),
        // Potassium and sodium: 2019 report. Neither has a UL; sodium has a CDRR.
        new(Nutrient.Potassium, DriKind.Ai,
            [2000, 2300, 2500, 3000, 3400, 3400, 3400, 3400, 2300, 2300, 2600, 2600, 2600, 2600]),
        new(Nutrient.Sodium, DriKind.Ai,
            [800, 1000, 1200, 1500, 1500, 1500, 1500, 1500, 1200, 1500, 1500, 1500, 1500, 1500],
            DriUpperKind.Cdrr,
            [1200, 1500, 1800, 2300, 2300, 2300, 2300, 2300, 1800, 2300, 2300, 2300, 2300, 2300]),
    ];

    private static readonly int GroupCount = Enum.GetValues<DriGroup>().Length;

    /// <summary>
    /// The nutrients with reference values, in the catalogue's display order (<see cref="Nutrient.All"/>): the
    /// vitamins and minerals, sodium and potassium included.
    /// </summary>
    public static IReadOnlyList<Nutrient> Nutrients { get; } =
        [.. Nutrient.All.Where(n => Rows.Any(r => ReferenceEquals(r.Nutrient, n)))];

    /// <summary>
    /// The group for a sex and an age in whole years (<see cref="Ages.Years"/>), or null when there is none: under 1
    /// year, or 9 and over with no sex recorded. Children under 9 share values whatever their sex.
    /// </summary>
    public static DriGroup? GroupFor(Sex? sex, int ageYears)
    {
        if (ageYears < 1) return null;
        if (ageYears <= 3) return DriGroup.Children1To3;
        if (ageYears <= 8) return DriGroup.Children4To8;
        if (sex is not { } s) return null;

        var band = ageYears switch
        {
            <= 13 => 0,
            <= 18 => 1,
            <= 30 => 2,
            <= 50 => 3,
            <= 70 => 4,
            _ => 5,
        };
        return (DriGroup)((s == Sex.Male ? (int)DriGroup.Males9To13 : (int)DriGroup.Females9To13) + band);
    }

    /// <summary>The reference values for every nutrient in <see cref="Nutrients"/> for <paramref name="group"/>, in that order.</summary>
    public static IReadOnlyList<NutrientDri> For(DriGroup group)
    {
        var index = (int)group;
        if (index < 0 || index >= GroupCount)
        {
            throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown DRI group");
        }

        return [.. Nutrients.Select(n => Rows.First(r => ReferenceEquals(r.Nutrient, n)).For(group))];
    }

    /// <summary>The reference values for one nutrient and group, or null when the app has none for it (macronutrients, alcohol, caffeine).</summary>
    public static NutrientDri? For(Nutrient nutrient, DriGroup group) =>
        For(group).FirstOrDefault(d => ReferenceEquals(d.Nutrient, nutrient));

    private sealed class Row
    {
        public Row(Nutrient nutrient, DriKind kind, double[] recommended, DriUpperKind upperKind = DriUpperKind.Ul, double[]? upper = null)
        {
            if (recommended.Length != 14 || upper is { Length: not 14 })
            {
                throw new ArgumentException($"Every DRI row needs 14 groups ({nutrient.Code})");
            }

            Nutrient = nutrient;
            Kind = kind;
            Recommended = recommended;
            UpperKind = upperKind;
            Upper = upper;
        }

        public Nutrient Nutrient { get; }

        private DriKind Kind { get; }

        private double[] Recommended { get; }

        private DriUpperKind UpperKind { get; }

        private double[]? Upper { get; }

        public NutrientDri For(DriGroup group)
        {
            var i = (int)group;
            return new NutrientDri(Nutrient, group, Recommended[i], Kind, Upper is null ? null : new DriUpper(Upper[i], UpperKind));
        }
    }
}
