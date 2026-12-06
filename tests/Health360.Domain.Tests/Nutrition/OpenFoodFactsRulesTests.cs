using Health360.Domain.Nutrition;

namespace Health360.Domain.Tests.Nutrition;

public class OpenFoodFactsRulesTests
{
    [Theory]
    [InlineData(new[] { "en:spreads" }, null, "400 g", FoodBasis.Mass)]
    [InlineData(new[] { "en:spreads" }, "kg", null, FoodBasis.Mass)]
    [InlineData(new[] { "en:beverages", "en:sodas" }, null, "330 ml", FoodBasis.Volume)]
    [InlineData(new[] { "en:beverages" }, null, "12 fl oz", FoodBasis.Volume)] // "fl oz" is volume, not ounces
    [InlineData(new[] { "en:beverages" }, "l", "", FoodBasis.Volume)]
    [InlineData(null, null, "400 g", FoodBasis.Mass)] // no categories reads as a non-beverage
    public void The_basis_needs_the_category_and_the_quantity_to_agree(string[]? categories, string? unit, string? quantity, FoodBasis expected) =>
        Assert.Equal(expected, OpenFoodFactsRules.Basis(categories, unit, quantity));

    [Theory]
    [InlineData(new[] { "en:olive-oils" }, null, "1 l")] // a non-beverage sold by volume is still per 100 g
    [InlineData(new[] { "en:beverages" }, null, "500 g")] // a beverage sold by weight
    [InlineData(new[] { "en:spreads" }, null, null)] // no quantity
    [InlineData(new[] { "en:spreads" }, null, "1 jar")]
    public void Any_other_combination_is_unknown(string[] categories, string? unit, string? quantity) =>
        Assert.Null(OpenFoodFactsRules.Basis(categories, unit, quantity));

    [Theory]
    [InlineData(15d, "g", null, FoodBasis.Mass, 15d)]
    [InlineData(250d, null, "1 glass (250 ml)", FoodBasis.Volume, 250d)]
    [InlineData(30d, "g", null, FoodBasis.Volume, null)] // a drink's serving in g isn't ml
    [InlineData(30d, null, "1 cup (240 ml / 30 g)", FoodBasis.Mass, null)] // names both
    [InlineData(0d, "g", null, FoodBasis.Mass, null)]
    [InlineData(-5d, "g", null, FoodBasis.Mass, null)]
    public void A_serving_is_kept_only_in_the_basis_unit(double quantity, string? unit, string? text, FoodBasis basis, double? expected) =>
        Assert.Equal(expected, OpenFoodFactsRules.Serving(quantity, unit, text, basis));

    [Fact]
    public void Energy_is_kcal_else_kilojoules_over_4_184()
    {
        Assert.Equal(539, OpenFoodFactsRules.EnergyKcal(539, 2252));
        Assert.Equal(418.4 / 4.184, OpenFoodFactsRules.EnergyKcal(null, 418.4));
        Assert.Equal(100, OpenFoodFactsRules.EnergyKcal(-1, 418.4)!.Value, 12);
        Assert.Null(OpenFoodFactsRules.EnergyKcal(double.NaN, null));
    }

    [Theory]
    [InlineData("Ferrero, Nutella", "Ferrero")]
    [InlineData(" , Store", "Store")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_first_brand_is_kept(string? brands, string? expected) =>
        Assert.Equal(expected, OpenFoodFactsRules.FirstBrand(brands));
    [Theory]
    [InlineData(FoodBasis.Mass, 900d, 0d, 0d, 100d, true)] // pure fat: the most a label can declare
    [InlineData(FoodBasis.Mass, null, null, null, null, true)] // unknown values aren't impossible
    [InlineData(FoodBasis.Mass, 900.5, null, null, null, false)]
    [InlineData(FoodBasis.Volume, 969d, null, null, null, false)]
    [InlineData(FoodBasis.Mass, 400d, 100.1, null, null, false)]
    [InlineData(FoodBasis.Mass, 400d, null, 120d, null, false)]
    [InlineData(FoodBasis.Volume, 400d, null, 120d, null, true)] // 100 ml of a syrup can hold more than 100 g
    [InlineData(FoodBasis.Volume, 400d, null, 200d, null, true)]
    [InlineData(FoodBasis.Volume, 400d, null, null, 250d, false)] // but no drink is denser than 2 g/ml
    public void Impossible_values_are_implausible(FoodBasis basis, double? energy, double? protein, double? carbohydrate, double? fat, bool expected) =>
        Assert.Equal(expected, OpenFoodFactsRules.IsPlausible(basis, energy, protein, carbohydrate, fat));
}
