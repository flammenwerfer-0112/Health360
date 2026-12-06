using System.IO.Compression;
using System.Text;
using Health360.Domain.Nutrition;

namespace Health360.Importers.Tests;

public class OpenFoodFactsTests
{
    /// <summary>Lines in the JSONL export's own shape, trimmed to the fields that matter.</summary>
    internal static readonly string[] SampleLines =
    [
        """{"code":"3017620422003","product_name":"Nutella  hazelnut spread","brands":"Ferrero, Nutella","quantity":"400 g","serving_quantity":"15","serving_quantity_unit":"g","categories_tags":["en:spreads"],"countries_tags":["en:france","en:sweden"],"nutriments":{"energy-kcal_100g":539,"energy_100g":2252,"energy-kcal_serving":80.8,"proteins_100g":6.3,"carbohydrates_100g":"57.5","fat_100g":30.9,"saturated-fat_100g":10.6,"sodium_100g":0.0428,"salt_100g":0.107,"sugars_100g":56.3,"calcium_100g":"oops","calcium_unit":"mg","iron_100g":-1,"alcohol_100g":0,"vitamin-a_100g":0.0001}}""",
        """{"code":"5449000000996","product_name":"Cola","quantity":"330 ml","serving_quantity":330,"serving_size":"1 can (330 ml)","categories_tags":["en:beverages","en:sodas"],"countries_tags":["en:united-states"],"nutriments":{"energy_100g":180,"carbohydrates_100g":10.6,"sugars_100g":10.6,"caffeine_100g":0.0096}}""",
        """{"code":"036000291452","product_name":"Crackers","product_quantity_unit":"g","categories_tags":[],"countries_tags":["en:united-states"],"nutriments":{"energy-kcal_100g":480,"proteins_100g":"8","fat_100g":20,"sodium_100g":150}}""",
        """{"code":"0036000291452","product_name":"Crackers, again","quantity":"200 g","nutriments":{"energy-kcal_100g":480}}""",
        """{"code":"2000000000008","product_name":"Deli ham, weighed","quantity":"250 g","nutriments":{"energy-kcal_100g":110}}""",
        """{"code":"3017620422004","product_name":"Misread","quantity":"400 g","nutriments":{"energy-kcal_100g":539}}""",
        """{"code":"4006381333931","product_name":"Olive oil","quantity":"1 l","categories_tags":["en:olive-oils"],"nutriments":{"energy-kcal_100g":824}}""",
        """{"code":"5901234123457","product_name":"Gone","quantity":"100 g","obsolete":"on","nutriments":{"energy-kcal_100g":100}}""",
        """{"code":"96385074","product_name":"No energy","quantity":"100 g","nutriments":{"proteins_100g":3}}""",
        """{"code":"76222108","product_name":"Wrong column","quantity":"100 g","nutriments":{"energy-kcal_100g":2000}}""",
        """{"code":"50001125","product_name":"Too much protein","quantity":"100 g","nutriments":{"energy-kcal_100g":400,"proteins_100g":120}}""",
        """{"code":"10036000291459","product_name":"   ","quantity":"100 g","nutriments":{"energy-kcal_100g":400}}""",
        """not json""",
        "",
    ];

    internal static List<OpenFoodFactsFood> ReadLines(IEnumerable<string> lines, OpenFoodFactsTally tally, OpenFoodFactsFilter? filter = null) =>
        [.. OpenFoodFacts.Read(new StringReader(string.Join('\n', lines)), filter ?? OpenFoodFactsFilter.All, tally)];

    [Fact]
    public void A_product_maps_to_a_catalogue_food_in_its_basis_with_weighed_nutrients_in_their_own_units()
    {
        var foods = ReadLines(SampleLines, new OpenFoodFactsTally());

        var nutella = foods.Single(f => f.ExternalId == "3017620422003");
        Assert.Equal(("03017620422003", "Nutella hazelnut spread", "Ferrero", FoodBasis.Mass), (nutella.Barcode, nutella.Name, nutella.Brand, nutella.Basis));
        Assert.Equal((539d, 6.3, 57.5, 30.9), (nutella.Energy100, nutella.Protein100!.Value, nutella.Carbohydrate100!.Value, nutella.Fat100!.Value));
        // Sodium in g becomes mg exactly; salt, text, negative values, % vol alcohol and vitamin A are not imported.
        Assert.Equal(new Dictionary<string, double> { ["saturated_fat"] = 10.6, ["sodium"] = 42.8, ["sugars"] = 56.3 }, nutella.Nutrients100);
        Assert.Equal(15, nutella.Serving);
    }

    [Fact]
    public void A_beverage_sold_by_volume_is_per_100_ml_with_energy_from_kilojoules()
    {
        var cola = ReadLines(SampleLines, new OpenFoodFactsTally()).Single(f => f.ExternalId == "5449000000996");

        Assert.Equal(FoodBasis.Volume, cola.Basis);
        Assert.Equal(180 / 4.184, cola.Energy100);
        Assert.Null(cola.Protein100);
        Assert.Equal(9.6, cola.Nutrients100["caffeine"]);
        Assert.Equal(330, cola.Serving); // the serving text names only ml
        Assert.Null(cola.Brand);
    }

    [Fact]
    public void A_weighed_nutrient_over_100_g_per_100_g_is_dropped_and_the_product_kept()
    {
        var tally = new OpenFoodFactsTally();
        var crackers = ReadLines(SampleLines, tally).Single(f => f.ExternalId == "036000291452");

        Assert.Equal("00036000291452", crackers.Barcode);
        Assert.Equal(8, crackers.Protein100);
        Assert.Empty(crackers.Nutrients100);
        Assert.Null(crackers.Serving);
        Assert.Equal(1, tally.NutrientsDropped);
    }

    [Fact]
    public void Products_that_cannot_become_trustworthy_rows_are_counted_by_reason()
    {
        var tally = new OpenFoodFactsTally();
        var foods = ReadLines(SampleLines, tally);

        Assert.Equal(["3017620422003", "5449000000996", "036000291452"], foods.Select(f => f.ExternalId));
        Assert.Equal(13, tally.Read); // the blank line isn't a product
        Assert.Equal(3, tally.Kept);
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["barcode already read"] = 1, // the UPC-A again as an EAN-13: the first one wins
                ["basis unknown"] = 1, // an oil sold by the litre
                ["energy over 900 kcal per 100"] = 1, // kJ typed into the kcal field
                ["macronutrient over what 100 g or ml can hold"] = 1,
                ["no energy"] = 1,
                ["no name"] = 1,
                ["not a JSON product"] = 1,
                ["not a valid GTIN"] = 1,
                ["obsolete"] = 1,
                ["restricted circulation code"] = 1,
            },
            tally.Skipped);
        Assert.Equal(10, tally.SkippedTotal);
    }

    [Fact]
    public void A_country_filter_keeps_products_sold_in_any_of_its_countries()
    {
        var tally = new OpenFoodFactsTally();
        var foods = ReadLines(SampleLines, tally, new OpenFoodFactsFilter(new HashSet<string> { "en:sweden", "en:norway" }));

        Assert.Equal(["3017620422003"], foods.Select(f => f.ExternalId));
        Assert.Equal(10, tally.Skipped["not sold in the chosen countries"]); // checked after the JSON and obsolete checks
        Assert.Equal(12, tally.SkippedTotal);
    }

    [Fact]
    public void Codes_written_as_numbers_and_oddly_typed_fields_are_read_leniently()
    {
        var foods = ReadLines(
            ["""{"code":3017620422003,"product_name":"Spread","brands":42,"quantity":"400 g","categories_tags":"en:spreads","obsolete":false,"nutriments":{"energy-kcal_100g":"539","proteins_100g":{"x":1},"fat_100g":[1]}}"""],
            new OpenFoodFactsTally());

        var food = Assert.Single(foods);
        Assert.Equal(("3017620422003", "42", 539d), (food.ExternalId, food.Brand, food.Energy100));
        Assert.Null(food.Protein100);
        Assert.Null(food.Fat100);
    }

    [Fact]
    public void A_name_over_200_characters_or_a_brand_over_120_is_not_stored()
    {
        var tally = new OpenFoodFactsTally();
        var longBrand = new string('b', 121);
        var foods = ReadLines(
            [
                $$$"""{"code":"3017620422003","product_name":"{{{new string('n', 201)}}}","quantity":"1 kg","nutriments":{"energy-kcal_100g":100}}""",
                $$$"""{"code":"5449000000996","product_name":"Fine","brands":"{{{longBrand}}}","quantity":"1 kg","nutriments":{"energy-kcal_100g":100}}""",
            ],
            tally);

        Assert.Equal(1, tally.Skipped["name too long"]);
        Assert.Null(Assert.Single(foods).Brand);
    }

    [Fact]
    public void The_export_is_read_gzip_compressed_or_plain()
    {
        var text = string.Join('\n', SampleLines);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        compressed.Position = 0;
        using var fromGzip = OpenFoodFacts.OpenText(compressed);
        using var fromPlain = OpenFoodFacts.OpenText(new MemoryStream(Encoding.UTF8.GetBytes(text)));

        Assert.Equal(text, fromGzip.ReadToEnd());
        Assert.Equal(text, fromPlain.ReadToEnd());
    }
    [Fact]
    public void A_drinks_weighed_nutrient_that_cannot_fit_in_100_ml_is_dropped_not_overflowed()
    {
        var tally = new OpenFoodFactsTally();
        var foods = ReadLines(
            ["""{"code":"5449000000996","product_name":"Drink","quantity":"500 ml","categories_tags":["en:beverages"],"nutriments":{"energy-kcal_100g":100,"sodium_100g":1e300,"potassium_100g":250,"calcium_100g":0.12}}"""],
            tally);

        var drink = Assert.Single(foods);
        Assert.Equal(new Dictionary<string, double> { ["calcium"] = 120 }, drink.Nutrients100);
        Assert.Equal(2, tally.NutrientsDropped);
    }
}
