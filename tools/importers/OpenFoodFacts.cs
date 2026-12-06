using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Health360.Domain.Nutrition;

namespace Health360.Importers;

/// <summary>
/// One Open Food Facts product, mapped to the columns of <c>public.foods</c>: values per 100 g or 100 ml of
/// <paramref name="Basis"/>, null or absent when the product doesn't give them (unknown, not 0).
/// <paramref name="ExternalId"/> is the product's <c>code</c> as Open Food Facts stores it, and
/// <paramref name="Barcode"/> its 14-digit form, which is what lookups compare.
/// </summary>
public sealed record OpenFoodFactsFood(
    string ExternalId,
    string Barcode,
    string Name,
    string? Brand,
    FoodBasis Basis,
    double Energy100,
    double? Protein100,
    double? Carbohydrate100,
    double? Fat100,
    IReadOnlyDictionary<string, double> Nutrients100,
    double? Serving);

/// <summary>Which products to read: all of them, or those sold in any of <paramref name="Countries"/> (<c>countries_tags</c>, such as <c>en:sweden</c>).</summary>
public sealed record OpenFoodFactsFilter(IReadOnlySet<string> Countries)
{
    public static OpenFoodFactsFilter All { get; } = new(new HashSet<string>());
}

/// <summary>Products left out of a read, counted by reason (the dump has millions, so they aren't listed one by one).</summary>
public sealed class OpenFoodFactsTally
{
    private readonly SortedDictionary<string, int> skipped = new(StringComparer.Ordinal);

    public int Read { get; private set; }

    public int Kept { get; private set; }

    /// <summary>Nutrient values dropped from products that were kept (implausible for the basis).</summary>
    public int NutrientsDropped { get; internal set; }

    public IReadOnlyDictionary<string, int> Skipped => skipped;

    public int SkippedTotal => skipped.Values.Sum();

    internal void CountRead() => Read++;

    internal void CountKept() => Kept++;

    internal void Skip(string reason) => skipped[reason] = skipped.GetValueOrDefault(reason) + 1;
}

/// <summary>
/// The Open Food Facts product database (openfoodfacts.org; database under the Open Database License 1.0, contents
/// under the Database Contents License 1.0): its JSONL export, one product per line, plain or gzip-compressed
/// (<c>openfoodfacts-products.jsonl.gz</c>, from openfoodfacts.org/data). The export is several gigabytes, so it is
/// read as a stream, one line at a time.
/// </summary>
/// <remarks>
/// A product is read the way the API's live barcode lookup reads it (<see cref="OpenFoodFactsRules"/>), so an
/// imported row and a live answer agree. Values are Open Food Facts' normalized <c>_100g</c> fields, which are per
/// 100 ml for a liquid and in grams for every weighed nutrient (kcal for <c>energy-kcal</c>, kJ for <c>energy</c>);
/// the contributor's own <c>_value</c> and <c>_unit</c> are not used, as Open Food Facts advises. The mapping, skips
/// and their reasons are in docs/calculations.md (Open Food Facts import).
/// </remarks>
public static partial class OpenFoodFacts
{
    /// <summary>The <c>foods.source</c> of every row this importer writes.</summary>
    public const string Source = "open_food_facts";

    /// <summary>The <c>reference_datasets.code</c> of the import.</summary>
    public const string DatasetCode = "open-food-facts";

    /// <summary>The attribution notice Open Food Facts asks for (openfoodfacts.org/data), with both licences.</summary>
    public const string Attribution =
        "Contains data from Open Food Facts (openfoodfacts.org), made available under the Open Database License 1.0 " +
        "(opendatacommons.org/licenses/odbl/1-0); individual contents under the Database Contents License 1.0";

    /// <summary>The name of the one portion a product's serving size becomes.</summary>
    public const string ServingPortionName = "1 serving";

    private const int MaxNameLength = 200;
    private const int MaxBrandLength = 120;
    private const double MaxPortionAmount = 100000;

    /// <summary>The most grams of one nutrient 100 ml can hold: no food or drink is denser than 2 g/ml.</summary>
    private const double MaxWeighed100Ml = 200;

    private const decimal Milligrams = 1_000m;
    private const decimal Micrograms = 1_000_000m;

    /// <summary>
    /// The other nutrients, by Open Food Facts nutriment name, and the factor from its grams to the nutrient's own
    /// unit. Vitamins whose label measure varies by market (vitamin A as RE or RAE, vitamin E as α-TE or
    /// α-tocopherol, niacin as NE or preformed, folate as total or DFE, vitamin K as K1 or K1 + K2) are left out, as
    /// is alcohol, which Open Food Facts gives in % vol rather than grams.
    /// </summary>
    private static readonly (string Name, Nutrient Nutrient, decimal Factor)[] OtherNutrients =
    [
        ("saturated-fat", Nutrient.SaturatedFat, 1m),
        ("trans-fat", Nutrient.TransFat, 1m),
        ("cholesterol", Nutrient.Cholesterol, Milligrams),
        ("sodium", Nutrient.Sodium, Milligrams),
        ("fiber", Nutrient.Fiber, 1m),
        ("sugars", Nutrient.Sugars, 1m),
        ("added-sugars", Nutrient.AddedSugars, 1m),
        ("polyols", Nutrient.SugarAlcohols, 1m),
        ("vitamin-d", Nutrient.VitaminD, Micrograms),
        ("calcium", Nutrient.Calcium, Milligrams),
        ("iron", Nutrient.Iron, Milligrams),
        ("potassium", Nutrient.Potassium, Milligrams),
        ("vitamin-c", Nutrient.VitaminC, Milligrams),
        ("vitamin-b1", Nutrient.Thiamin, Milligrams),
        ("vitamin-b2", Nutrient.Riboflavin, Milligrams),
        ("vitamin-b6", Nutrient.VitaminB6, Milligrams),
        ("vitamin-b12", Nutrient.VitaminB12, Micrograms),
        ("biotin", Nutrient.Biotin, Micrograms),
        ("pantothenic-acid", Nutrient.PantothenicAcid, Milligrams),
        ("phosphorus", Nutrient.Phosphorus, Milligrams),
        ("iodine", Nutrient.Iodine, Micrograms),
        ("magnesium", Nutrient.Magnesium, Milligrams),
        ("zinc", Nutrient.Zinc, Milligrams),
        ("selenium", Nutrient.Selenium, Micrograms),
        ("copper", Nutrient.Copper, Milligrams),
        ("manganese", Nutrient.Manganese, Milligrams),
        ("molybdenum", Nutrient.Molybdenum, Micrograms),
        ("caffeine", Nutrient.Caffeine, Milligrams),
    ];

    private static readonly JsonSerializerOptions JsonOptions = new() { NumberHandling = JsonNumberHandling.Strict };

    /// <summary>
    /// Opens an export for reading as text: gzip-compressed when it starts with the gzip magic bytes, plain otherwise.
    /// </summary>
    public static StreamReader OpenText(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var buffered = new BufferedStream(file, 1 << 16);
        Span<byte> magic = stackalloc byte[2];
        var read = buffered.ReadAtLeast(magic, 2, throwOnEndOfStream: false);
        buffered.Seek(0, SeekOrigin.Begin);
        Stream text = read == 2 && magic[0] == 0x1f && magic[1] == 0x8b ? new GZipStream(buffered, CompressionMode.Decompress) : buffered;
        return new StreamReader(text, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
    }

    /// <summary>
    /// The products to import, in file order, as the lines are read. A product is left out, and counted in
    /// <paramref name="tally"/> by reason, when it can't become a trustworthy catalogue row (see
    /// <see cref="Map"/>) or its barcode was already read: the first product with a barcode wins, whichever form of
    /// the code it was stored under.
    /// </summary>
    public static IEnumerable<OpenFoodFactsFood> Read(TextReader lines, OpenFoodFactsFilter filter, OpenFoodFactsTally tally)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(tally);

        // A 14-digit code fits in a long, so the set stays small for millions of products.
        var seen = new HashSet<long>();
        while (lines.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            tally.CountRead();
            var food = Map(line, filter, tally, out var reason);
            if (food is null)
            {
                tally.Skip(reason!);
                continue;
            }

            if (!seen.Add(long.Parse(food.Barcode, CultureInfo.InvariantCulture)))
            {
                tally.Skip("barcode already read");
                continue;
            }

            tally.CountKept();
            yield return food;
        }
    }

    /// <summary>
    /// Maps one line of the export, or returns null with the reason: not a JSON object, marked obsolete, not sold in
    /// a filtered country, a code that isn't a valid GTIN or is a restricted circulation number (a store's own code,
    /// such as a weighed deli item, which other stores reuse), no name or one over 200 characters, an unknown basis
    /// (<see cref="OpenFoodFactsRules.Basis"/>), no energy or more than 900 kcal per 100, or more than 100 g of
    /// protein, carbohydrate or fat per 100 g (<see cref="OpenFoodFactsRules.IsPlausible"/>). A weighed nutrient over
    /// 100 g per 100 g, or 200 g per 100 ml, is dropped from a product otherwise kept, and counted.
    /// </summary>
    internal static OpenFoodFactsFood? Map(string line, OpenFoodFactsFilter filter, OpenFoodFactsTally tally, out string? reason)
    {
        Product? product;
        try
        {
            product = JsonSerializer.Deserialize<Product>(line, JsonOptions);
        }
        catch (JsonException)
        {
            product = null;
        }

        if (product is null)
        {
            reason = "not a JSON product";
            return null;
        }

        if (product.Obsolete)
        {
            reason = "obsolete";
            return null;
        }

        if (filter.Countries.Count > 0 && product.Countries?.Any(filter.Countries.Contains) != true)
        {
            reason = "not sold in the chosen countries";
            return null;
        }

        var code = product.Code?.Trim();
        if (Gtin.Normalize(code) is not { } gtin)
        {
            reason = "not a valid GTIN";
            return null;
        }

        if (Gtin.IsRestrictedCirculation(gtin))
        {
            reason = "restricted circulation code";
            return null;
        }

        var name = Clean(product.Name);
        if (name is null || name.Length > MaxNameLength)
        {
            reason = name is null ? "no name" : "name too long";
            return null;
        }

        if (OpenFoodFactsRules.Basis(product.Categories, product.QuantityUnit, product.Quantity) is not { } basis)
        {
            reason = "basis unknown";
            return null;
        }

        var n = product.Nutriments;
        if (OpenFoodFactsRules.EnergyKcal(n?.Number("energy-kcal_100g"), n?.Number("energy_100g")) is not { } energy)
        {
            reason = "no energy";
            return null;
        }

        var protein = OpenFoodFactsRules.Amount(n?.Number("proteins_100g"));
        var carbohydrate = OpenFoodFactsRules.Amount(n?.Number("carbohydrates_100g"));
        var fat = OpenFoodFactsRules.Amount(n?.Number("fat_100g"));
        if (!OpenFoodFactsRules.IsPlausible(basis, energy, protein, carbohydrate, fat))
        {
            reason = energy > OpenFoodFactsRules.MaxEnergy100 ? "energy over 900 kcal per 100" : "macronutrient over 100 g per 100 g";
            return null;
        }

        var nutrients = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var (offName, nutrient, factor) in OtherNutrients)
        {
            if (OpenFoodFactsRules.Amount(n?.Number(offName + "_100g")) is not { } grams)
            {
                continue;
            }

            // 100 g can't hold more than 100 g of anything; 100 ml of a food no denser than 2 g/ml, not more than 200.
            if (grams > (basis == FoodBasis.Mass ? 100 : MaxWeighed100Ml) || Scale(grams, factor) is not { } amount)
            {
                tally.NutrientsDropped++;
                continue;
            }

            nutrients[nutrient.Code] = amount;
        }

        var serving = OpenFoodFactsRules.Serving(product.ServingQuantity, product.ServingQuantityUnit, product.ServingSize, basis);
        var brand = Clean(OpenFoodFactsRules.FirstBrand(product.Brands));
        reason = null;
        return new OpenFoodFactsFood(
            code!,
            gtin,
            name,
            brand is { Length: <= MaxBrandLength } ? brand : null,
            basis,
            energy,
            protein,
            carbohydrate,
            fat,
            nutrients,
            serving is <= MaxPortionAmount ? serving : null);
    }

    /// <summary>
    /// Grams in the nutrient's unit, through decimal so an exact factor gives the decimal answer (0.0024 g of sodium
    /// is 2.4 mg, not 2.4000000000000004). Callers pass at most 200 g, so the result always fits; anything else is null.
    /// </summary>
    private static double? Scale(double grams, decimal factor)
    {
        if (factor == 1m)
        {
            return grams;
        }

        try
        {
            var scaled = (double)((decimal)grams * factor);
            return double.IsFinite(scaled) ? scaled : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Spaces().Replace(text.Trim(), " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    internal sealed record Product(
        [property: JsonPropertyName("code"), JsonConverter(typeof(LenientText))] string? Code,
        [property: JsonPropertyName("product_name"), JsonConverter(typeof(LenientText))] string? Name,
        [property: JsonPropertyName("brands"), JsonConverter(typeof(LenientText))] string? Brands,
        [property: JsonPropertyName("quantity"), JsonConverter(typeof(LenientText))] string? Quantity,
        [property: JsonPropertyName("product_quantity_unit"), JsonConverter(typeof(LenientText))] string? QuantityUnit,
        [property: JsonPropertyName("serving_quantity"), JsonConverter(typeof(LenientNumber))] double? ServingQuantity,
        [property: JsonPropertyName("serving_quantity_unit"), JsonConverter(typeof(LenientText))] string? ServingQuantityUnit,
        [property: JsonPropertyName("serving_size"), JsonConverter(typeof(LenientText))] string? ServingSize,
        [property: JsonPropertyName("categories_tags"), JsonConverter(typeof(LenientTags))] List<string>? Categories,
        [property: JsonPropertyName("countries_tags"), JsonConverter(typeof(LenientTags))] List<string>? Countries,
        [property: JsonPropertyName("obsolete"), JsonConverter(typeof(LenientFlag))] bool Obsolete,
        [property: JsonPropertyName("nutriments"), JsonConverter(typeof(LenientNutriments))] Nutriments? Nutriments);

    /// <summary>The <c>nutriments</c> object's numbers by name; text that is no number, and anything else, is left out.</summary>
    internal sealed class Nutriments(Dictionary<string, double> values)
    {
        public double? Number(string name) => values.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>A number, or a string holding one; anything else is unknown, so one bad field never fails a product.</summary>
    private sealed class LenientNumber : JsonConverter<double?>
    {
        public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadNumber(ref reader);

        public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary>A string, or a number written as one (some codes are); anything else is unknown.</summary>
    private sealed class LenientText : JsonConverter<string?>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                    return reader.GetString();
                case JsonTokenType.Number:
                    return System.Text.Encoding.UTF8.GetString(reader.ValueSpan);
                default:
                    reader.Skip();
                    return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary>An array's strings; anything else is unknown.</summary>
    private sealed class LenientTags : JsonConverter<List<string>?>
    {
        public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                return null;
            }

            var tags = new List<string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    tags.Add(reader.GetString()!);
                }
                else
                {
                    reader.Skip();
                }
            }

            return tags;
        }

        public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary><c>obsolete</c> is set as <c>"on"</c> or <c>true</c>; anything else is not obsolete.</summary>
    private sealed class LenientFlag : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.True:
                    return true;
                case JsonTokenType.String:
                    return reader.GetString() is "on" or "true" or "1";
                default:
                    reader.Skip();
                    return false;
            }
        }

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary>The <c>nutriments</c> object, keeping only the <c>_100g</c> numbers (the rest is per serving or text).</summary>
    private sealed class LenientNutriments : JsonConverter<Nutriments?>
    {
        public override Nutriments? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                return null;
            }

            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                reader.Read();
                if (!name.EndsWith("_100g", StringComparison.Ordinal))
                {
                    reader.Skip();
                }
                else if (ReadNumber(ref reader) is { } value)
                {
                    // A repeated name keeps its first value.
                    values.TryAdd(name, value);
                }
            }

            return new Nutriments(values);
        }

        public override void Write(Utf8JsonWriter writer, Nutriments? value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    private static double? ReadNumber(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetDouble(out var number) ? number : null;
            case JsonTokenType.String:
                return double.TryParse(reader.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
            default:
                reader.Skip();
                return null;
        }
    }
}
