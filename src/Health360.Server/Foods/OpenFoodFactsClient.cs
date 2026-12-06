using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Microsoft.Extensions.Options;

namespace Health360.Server.Foods;

/// <summary>Finds Open Food Facts products by barcode through its product API (v2).</summary>
public sealed class OpenFoodFactsClient(IHttpClientFactory httpClientFactory, IOptions<OpenFoodFactsOptions> options, OpenFoodFactsUpstreamBudget budget)
{
    public const string HttpClientName = "off";

    private const string Fields = "code,product_name,brands,quantity,product_quantity_unit,serving_quantity,serving_quantity_unit,serving_size,categories_tags,nutriments";

    /// <summary>
    /// The product with this GTIN, or null. Open Food Facts stores a UPC-A as 13 digits (with one leading zero) and
    /// an EAN-8 as 8, so a code is asked for in each form it fits (<see cref="LookupForms"/>) until one is found.
    /// A product whose basis can't be established (<see cref="BasisOf"/>) is skipped, which reads as not found, so the
    /// app offers a label scan instead of values per the wrong basis. Its values are the crowd-sourced ones as
    /// entered; the confirm screen's checks apply to them as to any label.
    /// </summary>
    public async Task<BarcodeMatch?> FindAsync(string gtin14, CancellationToken cancellationToken)
    {
        var http = httpClientFactory.CreateClient(HttpClientName);
        http.BaseAddress = options.Value.BaseAddress;

        foreach (var form in LookupForms(gtin14))
        {
            // A caller that has already gone away must not spend the shared allowance on a request never sent.
            cancellationToken.ThrowIfCancellationRequested();
            if (!budget.TryTake())
            {
                throw new OpenFoodFactsBudgetExhaustedException();
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, $"product/{form}.json?fields={Fields}");
            request.Headers.UserAgent.ParseAdd(options.Value.UserAgent);

            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                continue;
            }

            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<ProductResponse>(cancellationToken).ConfigureAwait(false);
            if (body?.Status != 1 || body.Product is not { } product || BasisOf(product) is not { } basis)
            {
                continue;
            }

            var nutriments = product.Nutriments;
            var energy = OpenFoodFactsRules.EnergyKcal(nutriments?.EnergyKcal, nutriments?.EnergyKj);
            var protein = OpenFoodFactsRules.Amount(nutriments?.Protein);
            var carbohydrate = OpenFoodFactsRules.Amount(nutriments?.Carbohydrate);
            var fat = OpenFoodFactsRules.Amount(nutriments?.Fat);
            if (!OpenFoodFactsRules.IsPlausible(basis, energy, protein, carbohydrate, fat))
            {
                // Impossible values (kJ typed as kcal, say) read as not found, as the import skips them, so the app
                // offers a label scan instead.
                continue;
            }

            return new BarcodeMatch(
                BarcodeSource.OpenFoodFacts,
                body.Code ?? form,
                gtin14,
                product.Name?.Trim() ?? "",
                OpenFoodFactsRules.FirstBrand(product.Brands),
                basis,
                energy,
                protein,
                carbohydrate,
                fat,
                ServingOf(product, basis));
        }

        return null;
    }

    /// <summary>The forms of a 14-digit GTIN Open Food Facts may hold: 13 digits (or 14 when it needs all of them), and 8 for an EAN-8.</summary>
    internal static IEnumerable<string> LookupForms(string gtin14)
    {
        var significant = gtin14.TrimStart('0').Length;
        yield return significant <= 13 ? gtin14[1..] : gtin14;
        if (significant <= 8)
        {
            yield return gtin14[6..];
        }
    }

    /// <summary>What a product's values are per 100 of (<see cref="OpenFoodFactsRules.Basis"/>), or null when unknown.</summary>
    internal static FoodBasis? BasisOf(Product product) =>
        OpenFoodFactsRules.Basis(product.Categories, product.QuantityUnit, product.Quantity);

    /// <summary>The serving size in g or ml of <paramref name="basis"/> (<see cref="OpenFoodFactsRules.Serving"/>), or null.</summary>
    internal static double? ServingOf(Product product, FoodBasis basis) =>
        OpenFoodFactsRules.Serving(product.ServingQuantity, product.ServingQuantityUnit, product.ServingSize, basis);

    internal sealed record ProductResponse(
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("status")] int? Status,
        [property: JsonPropertyName("product")] Product? Product);

    internal sealed record Product(
        [property: JsonPropertyName("product_name")] string? Name,
        [property: JsonPropertyName("brands")] string? Brands,
        [property: JsonPropertyName("quantity")] string? Quantity,
        [property: JsonPropertyName("product_quantity_unit")] string? QuantityUnit,
        [property: JsonPropertyName("serving_quantity"), JsonConverter(typeof(LenientNumber))] double? ServingQuantity,
        [property: JsonPropertyName("serving_quantity_unit")] string? ServingQuantityUnit,
        [property: JsonPropertyName("serving_size")] string? ServingSize,
        [property: JsonPropertyName("categories_tags")] List<string>? Categories,
        [property: JsonPropertyName("nutriments")] Nutriments? Nutriments);

    internal sealed record Nutriments(
        [property: JsonPropertyName("energy-kcal_100g"), JsonConverter(typeof(LenientNumber))] double? EnergyKcal,
        [property: JsonPropertyName("energy_100g"), JsonConverter(typeof(LenientNumber))] double? EnergyKj,
        [property: JsonPropertyName("proteins_100g"), JsonConverter(typeof(LenientNumber))] double? Protein,
        [property: JsonPropertyName("carbohydrates_100g"), JsonConverter(typeof(LenientNumber))] double? Carbohydrate,
        [property: JsonPropertyName("fat_100g"), JsonConverter(typeof(LenientNumber))] double? Fat);

    /// <summary>
    /// Open Food Facts is crowd-sourced: a number may arrive as a string, or as text that is no number at all. Either
    /// reads as a number or as unknown, so one bad field never fails the lookup.
    /// </summary>
    private sealed class LenientNumber : JsonConverter<double?>
    {
        public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    return reader.GetDouble();
                case JsonTokenType.String:
                    return double.TryParse(reader.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
                default:
                    reader.Skip();
                    return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }
}
