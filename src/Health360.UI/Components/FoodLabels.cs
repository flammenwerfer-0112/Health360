using Health360.Domain.Nutrition;

namespace Health360.UI.Components;

/// <summary>How the Food tab names units, meals and macronutrients.</summary>
internal static class FoodLabels
{
    public static string UnitName(string code) => code switch
    {
        "fl_oz" => "fl oz",
        "cup" => "cups",
        "l" => "L",
        _ => code,
    };

    public static string MealName(string code) => code switch
    {
        "breakfast" => "Breakfast",
        "lunch" => "Lunch",
        "dinner" => "Dinner",
        _ => "Snacks",
    };

    public static string MacroName(Nutrient nutrient) => nutrient.Code switch
    {
        "energy" => "Energy",
        "protein" => "Protein",
        "carbohydrate" => "Carbohydrate",
        _ => "Fat",
    };
}

/// <summary>
/// A number field an editor opened with a stored value: it shows the value rounded, and gives the stored one back,
/// exactly, while its text is left alone. A blank field is unknown, not 0.
/// </summary>
internal sealed class StoredNumber(double? stored, string format)
{
    private readonly string shown = stored?.ToString(format, System.Globalization.CultureInfo.CurrentCulture) ?? "";

    private string? typed;

    public string Text
    {
        get => typed ?? shown;
        set => typed = value;
    }

    /// <summary>The stored value, or what was typed, passed through <paramref name="convert"/>.</summary>
    /// <exception cref="ArgumentException">The text isn't a number.</exception>
    public double? Value(string what, double? original, Func<double, double>? convert = null)
    {
        if (Text == shown)
        {
            return original;
        }

        if (string.IsNullOrWhiteSpace(Text))
        {
            return null;
        }

        var number = Contracts.Body.NumberText.Parse(Text) ?? throw new ArgumentException($"Enter {what} as a number, or leave it blank.");
        return convert is null ? number : convert(number);
    }
}
