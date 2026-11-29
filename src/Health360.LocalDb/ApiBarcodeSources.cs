using System.Text.Json;
using System.Text.Json.Serialization;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;

namespace Health360.LocalDb;

/// <summary>
/// An online step of barcode lookup through the API: <c>GET foods/barcode/{gtin}/off</c> or <c>…/usda</c>
/// (<c>Health360.Server</c>'s <c>FoodEndpoints</c>). A 404 is <see cref="BarcodeStepStatus.NotFound"/>; anything that
/// isn't a readable match for the code asked (signed out, offline, 401, 429, 503, 502, or an answer for another code
/// or source) is <see cref="BarcodeStepStatus.Unavailable"/>, so the lookup says the source may still list it and
/// goes on to the next one.
/// </summary>
public sealed class ApiBarcodeSource : IBarcodeOnlineSource
{
    // As ASP.NET Core writes it (camelCase, enums as numbers), read strictly: a property the record needs that is
    // missing or null fails the answer rather than defaulting (a missing basis would otherwise read as Mass).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ApiClient api;
    private readonly string segment;

    private ApiBarcodeSource(ApiClient api, BarcodeSource source, string segment)
    {
        this.api = api ?? throw new ArgumentNullException(nameof(api));
        Source = source;
        this.segment = segment;
    }

    /// <summary>Open Food Facts, through <c>foods/barcode/{gtin}/off</c>.</summary>
    public static ApiBarcodeSource OpenFoodFacts(ApiClient api) => new(api, BarcodeSource.OpenFoodFacts, "off");

    /// <summary>USDA branded foods, through <c>foods/barcode/{gtin}/usda</c>.</summary>
    public static ApiBarcodeSource UsdaBranded(ApiClient api) => new(api, BarcodeSource.UsdaBranded, "usda");

    public BarcodeSource Source { get; }

    public async Task<BarcodeStepResult> FindAsync(string gtin, CancellationToken cancellationToken)
    {
        // BarcodeLookup passes the 14-digit form; anything else is refused here rather than sent.
        if (Gtin.Normalize(gtin) is not { } code || code != gtin)
        {
            throw new ArgumentException("Expected the 14-digit form of a valid GTIN.", nameof(gtin));
        }

        var response = await api.GetAsync($"foods/barcode/{code}/{segment}", cancellationToken).ConfigureAwait(false);
        return response.Status switch
        {
            ApiStatus.Ok when Parse(response.Body, Source, code) is { } match => BarcodeStepResult.Found(match),
            ApiStatus.NotFound => BarcodeStepResult.NotFound,
            _ => BarcodeStepResult.Unavailable,
        };
    }

    /// <summary>
    /// The match in an API answer, or null when it isn't one the app can use: not JSON (a captive portal's page),
    /// missing a field, for another source or code, with an unknown source or basis, or a nutrient value that is
    /// negative or not a number. A blank name is kept (as "", trimmed): the server sends one for a product listed
    /// without a name, and the source did answer, so it must not read as unreached.
    /// </summary>
    public static BarcodeMatch? Parse(string? body, BarcodeSource source, string gtin)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        BarcodeMatch? match;
        try
        {
            match = JsonSerializer.Deserialize<BarcodeMatch>(body, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (match is null || match.Source != source || match.Gtin != gtin || !Enum.IsDefined(match.Basis)
            || string.IsNullOrWhiteSpace(match.ExternalId))
        {
            return null;
        }

        double?[] values = [match.Energy, match.Protein, match.Carbohydrate, match.Fat, match.ServingSize];
        return values.All(v => v is null || (double.IsFinite(v.Value) && v.Value >= 0))
            ? match with { Name = match.Name.Trim() }
            : null;
    }

    /// <summary>A short status for diagnostics; never includes the code looked up.</summary>
    public override string ToString() => $"ApiBarcodeSource {{ Source = {Source} }}";
}

