using System.Text.Json;
using System.Text.Json.Nodes;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;

namespace Health360.Server.Tests.Contracts;

public sealed class LabelOcrContractTests
{
    private static readonly LabelOcrValues Column = new(120, null, 3, 24, 1.5, 3, null, null, null);

    private static LabelOcrOutput Readable(
        string? servingUnit = "g", double? servingSize = 30, LabelOcrValues? perServing = null, LabelOcrValues? per100 = null,
        string? per100Unit = null) =>
        new(true, "Oat Crunch", "3/4 cup (30g)", servingSize, servingUnit, perServing ?? Column, per100, per100Unit, ["Wheat"]);

    private static readonly LabelOcrOutput Unreadable = new(false, null, null, null, null, null, null, null, []);

    [Fact]
    public void The_output_schema_is_closed_and_requires_every_field()
    {
        var schema = StructuredOutputSchema.For(AiJsonContext.Default.LabelOcrOutput);

        Assert.False((bool)schema["additionalProperties"]!);
        string[] fields =
        [
            "readable", "productName", "servingSizeText", "servingSize", "servingSizeUnit", "perServing", "per100", "per100Unit",
            "allergens",
        ];
        Assert.Equal(fields, schema["required"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(fields, schema["properties"]!.AsObject().Select(p => p.Key));

        // Both columns share one closed shape whose every value is a number or null; nothing else, such as the
        // helper methods, leaks into it.
        foreach (var column in new[] { "perServing", "per100" })
        {
            var values = schema["properties"]![column]!;
            Assert.False((bool)values["additionalProperties"]!);
            Assert.Equal(9, values["required"]!.AsArray().Count);
            Assert.All(values["properties"]!.AsObject(), p =>
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"type":["number","null"]}"""), p.Value), p.Key));
        }
    }

    [Fact]
    public void Strict_parsing_rejects_a_missing_or_unknown_field_and_numbers_as_strings()
    {
        var valid = JsonSerializer.Serialize(Readable(), AiJsonContext.Default.LabelOcrOutput);
        var parsed = JsonSerializer.Deserialize(valid, AiJsonContext.Default.LabelOcrOutput)!;
        Assert.Equal(Column, parsed.PerServing);
        Assert.Equal(["Wheat"], parsed.Allergens);

        var missing = JsonNode.Parse(valid)!.AsObject();
        missing.Remove("servingSizeUnit");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(missing.ToJsonString(), AiJsonContext.Default.LabelOcrOutput));

        var text = JsonNode.Parse(valid)!.AsObject();
        text["servingSize"] = "30";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(text.ToJsonString(), AiJsonContext.Default.LabelOcrOutput));

        var extra = JsonNode.Parse(valid)!.AsObject();
        extra["calories"] = 1;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(extra.ToJsonString(), AiJsonContext.Default.LabelOcrOutput));
    }

    [Fact]
    public void Accepts_a_readable_label_and_an_empty_unreadable_one()
    {
        var validator = new LabelOcrOutputValidator();
        Assert.True(validator.Validate(Readable()).IsValid);
        Assert.True(validator.Validate(Readable(servingUnit: null, servingSize: null)).IsValid);
        Assert.True(validator.Validate(Readable(per100: Column, per100Unit: "ml")).IsValid);
        Assert.True(validator.Validate(Unreadable).IsValid);
    }

    public static TheoryData<string, LabelOcrOutput> Invalid => new()
    {
        { "serving unit", Readable(servingUnit: "oz") },
        { "per-100 unit", Readable(per100: Column, per100Unit: "100g") },
        { "serving without unit", Readable(servingUnit: null) },
        { "unit without serving", Readable(servingSize: null) },
        { "per-100 without unit", Readable(per100: Column) },
        { "unit without per-100", Readable(per100Unit: "g") },
        { "zero serving", Readable(servingSize: 0) },
        { "negative value", Readable(perServing: Column with { Fat = -1 }) },
        { "NaN value", Readable(perServing: Column with { Protein = double.NaN }) },
        { "infinite value", Readable(perServing: Column with { EnergyKj = double.PositiveInfinity }) },
        { "empty column", Readable(perServing: new(null, null, null, null, null, null, null, null, null)) },
        { "no column", Readable() with { PerServing = null } },
        { "blank name", Readable() with { ProductName = "  " } },
        { "long serving text", Readable() with { ServingSizeText = new string('x', 121) } },
        { "blank allergen", Readable() with { Allergens = [" "] } },
        { "too many allergens", Readable() with { Allergens = [.. Enumerable.Repeat("Milk", 21)] } },
        { "unreadable with values", Unreadable with { PerServing = Column } },
        { "unreadable with allergens", Unreadable with { Allergens = ["Milk"] } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Rejects_what_the_schema_cannot(string because, LabelOcrOutput output)
    {
        Assert.False(new LabelOcrOutputValidator().Validate(output).IsValid, because);
    }

    [Fact]
    public void Without_a_basis_the_weight_checks_are_skipped_but_the_energy_check_runs()
    {
        // 50 g of macros would fail a weight check against a small serving, but with no metric amount there is
        // nothing to weigh them against. The energy can't come from these macros either way.
        var output = Readable(servingUnit: null, servingSize: null, perServing: new(1000, null, 20, 20, 10, null, null, null, null));

        var reading = output.ToReading();
        Assert.Equal(FoodBasis.Volume, reading.Basis);
        var issue = Assert.Single(LabelChecks.Check(reading));
        Assert.Equal(LabelIssueKind.EnergyDoesNotMatchMacros, issue.Kind);
    }

    [Fact]
    public void The_basis_is_the_per_100_unit_else_the_servings()
    {
        Assert.Equal(FoodBasis.Mass, Readable(servingUnit: "g").ToFoodBasis());
        Assert.Equal(FoodBasis.Volume, Readable(servingUnit: "ml").ToFoodBasis());
        Assert.Equal(FoodBasis.Volume, Readable(servingUnit: "g", per100: Column, per100Unit: "ml").ToFoodBasis());
        Assert.Null(Readable(servingUnit: null, servingSize: null).ToFoodBasis());
    }

    [Fact]
    public void A_serving_in_grams_is_not_compared_with_a_per_100_ml_column()
    {
        // A syrup: 30 g a serving, 400 kcal per 100 ml. Without its density the columns can't be compared, so the
        // correct label is not flagged; the serving amount is still passed on as printed.
        var perServing = new LabelOcrValues(80, null, 0, 20, 0, null, null, null, null);
        var per100 = new LabelOcrValues(400, null, 0, 100, 0, null, null, null, null);
        var output = Readable(servingUnit: "g", servingSize: 30, perServing: perServing, per100: per100, per100Unit: "ml");

        var reading = output.ToReading();
        Assert.Equal(FoodBasis.Volume, reading.Basis);
        Assert.Null(reading.ServingSize);
        Assert.Empty(LabelChecks.Check(reading));
        Assert.Equal(30, output.ServingSize);

        // Read as if both were grams, the same values would be flagged.
        Assert.NotEmpty(LabelChecks.Check(reading with { Basis = FoodBasis.Mass, ServingSize = 30 }));
    }

    [Fact]
    public void A_photo_at_the_limit_is_accepted_and_one_over_it_refused()
    {
        var validator = new LabelOcrRequestValidator();
        var limit = LabelOcrRequestValidator.MaxImageBase64Chars;
        Assert.True(validator.Validate(new LabelOcrRequest(new string('A', limit))).IsValid);
        Assert.False(validator.Validate(new LabelOcrRequest(new string('A', limit + 4))).IsValid);
    }
}
