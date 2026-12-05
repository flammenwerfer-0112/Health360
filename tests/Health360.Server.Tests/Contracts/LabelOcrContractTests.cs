using System.Text.Json;
using System.Text.Json.Nodes;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;

namespace Health360.Server.Tests.Contracts;

public sealed class LabelOcrContractTests
{
    private static readonly LabelOcrValues Column = new(120, null, 3, 24, 1.5, 3, null, null, null);

    private static LabelOcrOutput Readable(
        string? basis = "g", double? servingSize = 30, LabelOcrValues? perServing = null, LabelOcrValues? per100 = null) =>
        new(true, "Oat Crunch", basis, "3/4 cup (30g)", servingSize, perServing ?? Column, per100, ["Wheat"]);

    private static readonly LabelOcrOutput Unreadable = new(false, null, null, null, null, null, null, []);

    [Fact]
    public void The_output_schema_is_closed_and_requires_every_field()
    {
        var schema = StructuredOutputSchema.For(AiJsonContext.Default.LabelOcrOutput);

        Assert.False((bool)schema["additionalProperties"]!);
        string[] fields = ["readable", "productName", "basis", "servingSizeText", "servingSize", "perServing", "per100", "allergens"];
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
        missing.Remove("basis");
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
        Assert.True(validator.Validate(Readable(basis: null, servingSize: null)).IsValid);
        Assert.True(validator.Validate(Unreadable).IsValid);
    }

    public static TheoryData<string, LabelOcrOutput> Invalid => new()
    {
        { "basis", Readable(basis: "oz") },
        { "serving without basis", Readable(basis: null) },
        { "per-100 without basis", Readable(basis: null, servingSize: null, per100: Column) },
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
        // 50 g of macros in a 30 g serving would fail the weight check, but without a basis the serving's unit is
        // unknown. The energy can't come from these macros either way.
        var output = Readable(basis: null, servingSize: null, perServing: new(1000, null, 20, 20, 10, null, null, null, null));

        var reading = output.ToReading();
        Assert.Equal(FoodBasis.Volume, reading.Basis);
        var issue = Assert.Single(LabelChecks.Check(reading));
        Assert.Equal(LabelIssueKind.EnergyDoesNotMatchMacros, issue.Kind);
    }

    [Fact]
    public void A_basis_maps_to_Domain()
    {
        Assert.Equal(FoodBasis.Mass, Readable(basis: "g").ToFoodBasis());
        Assert.Equal(FoodBasis.Volume, Readable(basis: "ml").ToFoodBasis());
        Assert.Null(Readable(basis: null, servingSize: null).ToFoodBasis());
    }
}
