using Health360.Domain.Nutrition;
using Health360.Domain.Physiology;
using static Health360.Domain.Tests.Properties;

namespace Health360.Domain.Tests.Nutrition;

/// <summary>
/// Dietary Reference Intakes (docs/calculations.md, "Dietary Reference Intakes"). Expected values are copied from the
/// NASEM summary tables (NCBI Bookshelf NBK545442, Appendix J), converted to the app's units where the table's differ.
/// </summary>
public class DietaryReferenceIntakesTests
{
    [Theory]
    [InlineData(null, 1, DriGroup.Children1To3)]
    [InlineData(null, 3, DriGroup.Children1To3)]
    [InlineData(Sex.Female, 4, DriGroup.Children4To8)]
    [InlineData(null, 8, DriGroup.Children4To8)]
    [InlineData(Sex.Male, 9, DriGroup.Males9To13)]
    [InlineData(Sex.Male, 13, DriGroup.Males9To13)]
    [InlineData(Sex.Male, 14, DriGroup.Males14To18)]
    [InlineData(Sex.Male, 19, DriGroup.Males19To30)]
    [InlineData(Sex.Male, 31, DriGroup.Males31To50)]
    [InlineData(Sex.Male, 50, DriGroup.Males31To50)]
    [InlineData(Sex.Male, 51, DriGroup.Males51To70)]
    [InlineData(Sex.Male, 70, DriGroup.Males51To70)]
    [InlineData(Sex.Male, 71, DriGroup.MalesOver70)]
    [InlineData(Sex.Female, 9, DriGroup.Females9To13)]
    [InlineData(Sex.Female, 18, DriGroup.Females14To18)]
    [InlineData(Sex.Female, 30, DriGroup.Females19To30)]
    [InlineData(Sex.Female, 45, DriGroup.Females31To50)]
    [InlineData(Sex.Female, 70, DriGroup.Females51To70)]
    [InlineData(Sex.Female, 102, DriGroup.FemalesOver70)]
    public void The_group_follows_the_reports_age_bands(Sex? sex, int age, DriGroup expected) =>
        Assert.Equal(expected, DietaryReferenceIntakes.GroupFor(sex, age));

    [Theory]
    [InlineData(null, 0)]
    [InlineData(Sex.Male, 0)]
    [InlineData(null, 9)]
    [InlineData(null, 40)]
    public void There_is_no_group_for_infants_or_without_a_sex_from_age_9(Sex? sex, int age) =>
        Assert.Null(DietaryReferenceIntakes.GroupFor(sex, age));

    [Fact]
    public void Every_vitamin_and_mineral_in_the_catalogue_has_values_in_display_order()
    {
        string[] expected =
        [
            "sodium", "vitamin_d", "calcium", "iron", "potassium", "vitamin_a", "vitamin_c", "vitamin_e", "vitamin_k",
            "thiamin", "riboflavin", "niacin", "vitamin_b6", "folate", "vitamin_b12", "biotin", "pantothenic_acid",
            "choline", "phosphorus", "iodine", "magnesium", "zinc", "selenium", "copper", "manganese", "molybdenum",
        ];
        Assert.Equal(expected, DietaryReferenceIntakes.Nutrients.Select(n => n.Code));

        foreach (var group in Enum.GetValues<DriGroup>())
        {
            var values = DietaryReferenceIntakes.For(group);
            Assert.Equal(expected, values.Select(v => v.Nutrient.Code));
            Assert.All(values, v =>
            {
                Assert.Equal(group, v.Group);
                Assert.True(v.Recommended > 0);
                // A UL below the recommended intake would be a transcription error, except for the supplement-only
                // magnesium UL, which is below the food RDA from age 9.
                if (v.Upper is { } upper && upper.Kind != DriUpperKind.UlSupplementalOnly)
                {
                    Assert.True(upper.Amount > v.Recommended, $"{v.Nutrient.Code} {group}");
                }
            });
        }
    }

    [Fact]
    public void Nutrients_outside_the_tables_have_no_values()
    {
        Assert.Null(DietaryReferenceIntakes.For(Nutrient.Protein, DriGroup.Males19To30));
        Assert.Null(DietaryReferenceIntakes.For(Nutrient.Caffeine, DriGroup.Males19To30));
        Assert.Null(DietaryReferenceIntakes.For(Nutrient.Fiber, DriGroup.Males19To30));
    }

    // Spot checks against the printed tables, chosen where groups differ.
    [Theory]
    // appJ_tab2: vitamins.
    [InlineData("vitamin_a", DriGroup.Females19To30, 700, DriKind.Rda)]
    [InlineData("vitamin_c", DriGroup.Females14To18, 65, DriKind.Rda)]
    [InlineData("vitamin_d", DriGroup.MalesOver70, 20, DriKind.Rda)]
    [InlineData("vitamin_d", DriGroup.Males51To70, 15, DriKind.Rda)]
    [InlineData("vitamin_k", DriGroup.Females31To50, 90, DriKind.Ai)]
    [InlineData("vitamin_b6", DriGroup.Males51To70, 1.7, DriKind.Rda)]
    [InlineData("vitamin_b6", DriGroup.Females51To70, 1.5, DriKind.Rda)]
    [InlineData("niacin", DriGroup.Females14To18, 14, DriKind.Rda)]
    [InlineData("choline", DriGroup.Females14To18, 400, DriKind.Ai)]
    [InlineData("biotin", DriGroup.Children4To8, 12, DriKind.Ai)]
    // appJ_tab3: elements.
    [InlineData("iron", DriGroup.Females31To50, 18, DriKind.Rda)]
    [InlineData("iron", DriGroup.Females51To70, 8, DriKind.Rda)]
    [InlineData("iron", DriGroup.Males14To18, 11, DriKind.Rda)]
    [InlineData("calcium", DriGroup.Females51To70, 1200, DriKind.Rda)]
    [InlineData("calcium", DriGroup.Males51To70, 1000, DriKind.Rda)]
    [InlineData("magnesium", DriGroup.Males14To18, 410, DriKind.Rda)]
    [InlineData("magnesium", DriGroup.Females19To30, 310, DriKind.Rda)]
    [InlineData("zinc", DriGroup.Females14To18, 9, DriKind.Rda)]
    [InlineData("copper", DriGroup.Males14To18, 0.89, DriKind.Rda)] // 890 µg
    [InlineData("manganese", DriGroup.Males19To30, 2.3, DriKind.Ai)]
    [InlineData("phosphorus", DriGroup.Females9To13, 1250, DriKind.Rda)]
    [InlineData("potassium", DriGroup.Females19To30, 2600, DriKind.Ai)]
    [InlineData("potassium", DriGroup.Males19To30, 3400, DriKind.Ai)]
    [InlineData("sodium", DriGroup.Children1To3, 800, DriKind.Ai)]
    public void Recommended_intakes_match_the_tables(string code, DriGroup group, double expected, DriKind kind)
    {
        Assert.True(Nutrient.TryParse(code, out var nutrient));
        var dri = DietaryReferenceIntakes.For(nutrient, group)!;
        Assert.True(Close(dri.Recommended, expected), $"{code}: {dri.Recommended}");
        Assert.Equal(kind, dri.Kind);
    }

    [Theory]
    // appJ_tab8: vitamins.
    [InlineData("vitamin_a", DriGroup.Children4To8, 900, DriUpperKind.UlPreformedVitaminAOnly)]
    [InlineData("vitamin_c", DriGroup.Males19To30, 2000, DriUpperKind.Ul)]
    [InlineData("vitamin_d", DriGroup.Children1To3, 63, DriUpperKind.Ul)]
    [InlineData("vitamin_e", DriGroup.Females14To18, 800, DriUpperKind.UlSupplementalOnly)]
    [InlineData("niacin", DriGroup.Males31To50, 35, DriUpperKind.UlSupplementalOnly)]
    [InlineData("folate", DriGroup.Males9To13, 600, DriUpperKind.UlSupplementalOnly)]
    [InlineData("vitamin_b6", DriGroup.Females14To18, 80, DriUpperKind.Ul)]
    [InlineData("choline", DriGroup.Males19To30, 3500, DriUpperKind.Ul)] // 3.5 g
    // appJ_tab9: elements.
    [InlineData("calcium", DriGroup.Females51To70, 2000, DriUpperKind.Ul)]
    [InlineData("calcium", DriGroup.Males14To18, 3000, DriUpperKind.Ul)]
    [InlineData("copper", DriGroup.Children4To8, 3, DriUpperKind.Ul)] // 3,000 µg
    [InlineData("iodine", DriGroup.Males14To18, 900, DriUpperKind.Ul)]
    [InlineData("iron", DriGroup.Females9To13, 40, DriUpperKind.Ul)]
    [InlineData("magnesium", DriGroup.Children1To3, 65, DriUpperKind.UlSupplementalOnly)]
    [InlineData("manganese", DriGroup.Females14To18, 9, DriUpperKind.Ul)]
    [InlineData("molybdenum", DriGroup.Males9To13, 1100, DriUpperKind.Ul)]
    [InlineData("phosphorus", DriGroup.MalesOver70, 3000, DriUpperKind.Ul)] // 3 g
    [InlineData("phosphorus", DriGroup.Females51To70, 4000, DriUpperKind.Ul)] // 4 g
    [InlineData("selenium", DriGroup.Children4To8, 150, DriUpperKind.Ul)]
    [InlineData("zinc", DriGroup.Males14To18, 34, DriUpperKind.Ul)]
    // appJ_tab7: sodium CDRR.
    [InlineData("sodium", DriGroup.Females9To13, 1800, DriUpperKind.Cdrr)]
    [InlineData("sodium", DriGroup.Males19To30, 2300, DriUpperKind.Cdrr)]
    public void Upper_values_match_the_tables(string code, DriGroup group, double expected, DriUpperKind kind)
    {
        Assert.True(Nutrient.TryParse(code, out var nutrient));
        var upper = DietaryReferenceIntakes.For(nutrient, group)!.Upper!;
        Assert.True(Close(upper.Amount, expected), $"{code}: {upper.Amount}");
        Assert.Equal(kind, upper.Kind);
    }

    [Theory]
    [InlineData("vitamin_k")]
    [InlineData("thiamin")]
    [InlineData("riboflavin")]
    [InlineData("vitamin_b12")]
    [InlineData("pantothenic_acid")]
    [InlineData("biotin")]
    [InlineData("potassium")]
    public void Nutrients_without_a_UL_in_the_tables_have_none(string code)
    {
        Assert.True(Nutrient.TryParse(code, out var nutrient));
        Assert.All(Enum.GetValues<DriGroup>(), g => Assert.Null(DietaryReferenceIntakes.For(nutrient, g)!.Upper));
    }

    [Fact]
    public void Only_total_intake_ULs_and_the_sodium_CDRR_apply_to_a_food_total()
    {
        Assert.True(new DriUpper(1, DriUpperKind.Ul).AppliesToFoodTotal);
        Assert.True(new DriUpper(1, DriUpperKind.Cdrr).AppliesToFoodTotal);
        Assert.False(new DriUpper(1, DriUpperKind.UlSupplementalOnly).AppliesToFoodTotal);
        Assert.False(new DriUpper(1, DriUpperKind.UlPreformedVitaminAOnly).AppliesToFoodTotal);
    }
}
