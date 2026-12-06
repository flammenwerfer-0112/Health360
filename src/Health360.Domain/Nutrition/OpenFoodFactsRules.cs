using System.Text.RegularExpressions;

namespace Health360.Domain.Nutrition;

/// <summary>
/// How an Open Food Facts product's fields are read, shared by the API's live barcode lookup and the catalogue
/// importer so the two never disagree about the same product. Open Food Facts is crowd-sourced: anything that can't
/// be read for certain is unknown (null), never assumed.
/// </summary>
public static partial class OpenFoodFactsRules
{
    /// <summary>kJ per kcal, the factor food labels use.</summary>
    public const double KilojoulesPerKilocalorie = 4.184;

    /// <summary>
    /// What a product's values are per 100 of. Open Food Facts names every column <c>_100g</c> and records no
    /// per-100 ml marker on the product: by its convention a beverage's values are per 100 ml and any other food's
    /// per 100 g, whatever the package is measured in (an olive oil sold by the litre is still per 100 g). So the
    /// basis needs both signals to agree: a beverage (<c>en:beverages</c> among its <c>categories_tags</c>) sold by
    /// volume is volume, and any other food sold by mass is mass. Every other combination (a non-beverage sold by
    /// volume, a beverage sold by mass, or no readable quantity) is unknown (null), so the app offers a label scan
    /// instead of values per the wrong basis.
    /// </summary>
    public static FoodBasis? Basis(IEnumerable<string>? categoriesTags, string? quantityUnit, string? quantity)
    {
        var isBeverage = categoriesTags?.Contains("en:beverages", StringComparer.Ordinal) == true;
        return (QuantityBasis(quantityUnit, quantity), isBeverage) switch
        {
            (FoodBasis.Volume, true) => FoodBasis.Volume,
            (FoodBasis.Mass, false) => FoodBasis.Mass,
            _ => null,
        };
    }

    /// <summary>
    /// The serving size in g or ml of <paramref name="basis"/>, or null. Open Food Facts gives <c>serving_quantity</c>
    /// in its own unit, which can differ from the product's basis (a drink with a serving recorded in g), so a serving
    /// is kept only when its unit is known to agree: <c>serving_quantity_unit</c> when given, else the
    /// <c>serving_size</c> text when it names only volume or only mass.
    /// </summary>
    public static double? Serving(double? servingQuantity, string? servingQuantityUnit, string? servingSize, FoodBasis basis)
    {
        if (Amount(servingQuantity) is not { } serving || serving <= 0)
        {
            return null;
        }

        var unit = servingQuantityUnit?.Trim().ToLowerInvariant() switch
        {
            "g" => FoodBasis.Mass,
            "ml" => FoodBasis.Volume,
            null or "" => TextBasis(servingSize),
            _ => (FoodBasis?)null,
        };
        return unit == basis ? serving : null;
    }

    /// <summary>Energy in kcal: <c>energy-kcal_100g</c>, else <c>energy_100g</c> (kJ) / 4.184.</summary>
    public static double? EnergyKcal(double? kcal, double? kilojoules) =>
        Amount(kcal) ?? Amount(kilojoules) / KilojoulesPerKilocalorie;

    /// <summary>The most energy 100 g or 100 ml can declare: 100 g of fat at the label factor of 9 kcal/g.</summary>
    public const double MaxEnergy100 = 900;

    /// <summary>
    /// Whether a product's values are possible at all, or a data-entry error: energy over 900 kcal per 100 (usually kJ
    /// typed as kcal, or per-serving values scaled by the wrong amount), or more of protein, carbohydrate or fat than
    /// 100 of the basis can hold (<see cref="MaxWeighed100"/>). Both the live lookup and the import treat a product
    /// that fails as not found.
    /// </summary>
    public static bool IsPlausible(FoodBasis basis, double? energy, double? protein, double? carbohydrate, double? fat)
    {
        var max = MaxWeighed100(basis);
        return !(energy > MaxEnergy100) && !(protein > max || carbohydrate > max || fat > max);
    }

    /// <summary>
    /// The most grams of one nutrient 100 of the basis can hold: 100 g in 100 g, and 200 g in 100 ml, since no food or
    /// drink is denser than 2 g/ml.
    /// </summary>
    public static double MaxWeighed100(FoodBasis basis) => basis == FoodBasis.Mass ? 100 : 200;

    /// <summary>A finite, non-negative amount, or null.</summary>
    public static double? Amount(double? value) => value is { } v && double.IsFinite(v) && v >= 0 ? v : null;

    /// <summary>The first of a comma-separated <c>brands</c> list, or null.</summary>
    public static string? FirstBrand(string? brands) =>
        brands?.Split(',', 2, StringSplitOptions.TrimEntries).FirstOrDefault(b => b.Length > 0);

    /// <summary>Volume or mass when the text names one and not the other; null otherwise.</summary>
    private static FoodBasis? TextBasis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // A fluid ounce names "oz" too, so it is taken out before looking for mass.
        var volume = VolumeText().IsMatch(text);
        var mass = MassText().IsMatch(VolumeText().Replace(text, " "));
        return (volume, mass) switch
        {
            (true, false) => FoodBasis.Volume,
            (false, true) => FoodBasis.Mass,
            _ => null,
        };
    }

    /// <summary>What the package is measured in, from its quantity unit or text; null when neither says.</summary>
    private static FoodBasis? QuantityBasis(string? quantityUnit, string? quantity)
    {
        var unit = quantityUnit?.Trim().ToLowerInvariant();
        if (unit is "ml" or "cl" or "dl" or "l")
        {
            return FoodBasis.Volume;
        }

        if (unit is "g" or "kg" or "mg" or "oz" or "lb")
        {
            return FoodBasis.Mass;
        }

        if (string.IsNullOrWhiteSpace(quantity))
        {
            return null;
        }

        // Volume first: "fl oz" also contains "oz".
        if (VolumeText().IsMatch(quantity))
        {
            return FoodBasis.Volume;
        }

        return MassText().IsMatch(quantity) ? FoodBasis.Mass : null;
    }

    [GeneratedRegex(@"(?<![a-z])(ml|cl|dl|l|litres?|liters?|fl\.?\s*oz)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeText();

    [GeneratedRegex(@"(?<![a-z])(g|kg|mg|gr|grams?|oz|lbs?)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MassText();
}
