using Health360.Domain.Nutrition;
using Health360.Server.Auth;
using Health360.Server.Foods;
using Npgsql;

namespace Health360.Server.Endpoints;

/// <summary>
/// Barcode lookup. A household's own foods are looked up on the device first (they sync), so the server answers
/// only for the online steps; it reads no user data. The Open Food Facts step answers from the imported catalogue
/// when it holds the product, and asks Open Food Facts only when it doesn't.
/// </summary>
public static class FoodEndpoints
{
    public static IEndpointRouteBuilder MapFoodEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/foods/barcode/{code}/usda", UsdaAsync).RequireRateLimiting(FoodServices.RateLimitPolicy);
        app.MapGet("/foods/barcode/{code}/off", OpenFoodFactsAsync).RequireRateLimiting(FoodServices.OpenFoodFactsRateLimitPolicy);
        return app;
    }

    private static readonly Action<ILogger, System.Net.HttpStatusCode?, Exception?> LogUsdaFailure =
        LoggerMessage.Define<System.Net.HttpStatusCode?>(LogLevel.Warning, new EventId(1, "UsdaLookupFailed"), "USDA barcode lookup failed with status {Status}.");

    private static readonly Action<ILogger, System.Net.HttpStatusCode?, Exception?> LogOffFailure =
        LoggerMessage.Define<System.Net.HttpStatusCode?>(LogLevel.Warning, new EventId(2, "OpenFoodFactsLookupFailed"), "Open Food Facts barcode lookup failed with status {Status}.");

    private static readonly Action<ILogger, string, string?, Exception?> LogCatalogueFailure =
        LoggerMessage.Define<string, string?>(
            LogLevel.Warning, new EventId(3, "OpenFoodFactsCatalogueFailed"),
            "Open Food Facts catalogue read failed ({Error}, SQLSTATE {SqlState}); asking Open Food Facts.");

    private static async Task<IResult> OpenFoodFactsAsync(
        string code,
        SignedInUser user,
        IOpenFoodFactsCatalogue catalogue,
        OpenFoodFactsClient off,
        ILogger<OpenFoodFactsClient> logger,
        CancellationToken cancellationToken)
    {
        var gtin = Gtin.Normalize(code);
        if (gtin is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Not a valid barcode."] });
        }

        // A store's or company's own code (a weighed deli item, say) names different products in different stores, so
        // Open Food Facts' entry for it may be anyone's. The import leaves these codes out, and so does the live step.
        if (Gtin.IsRestrictedCirculation(gtin))
        {
            return Results.NotFound();
        }

        try
        {
            if (await catalogue.FindAsync(user, gtin, cancellationToken).ConfigureAwait(false) is { } imported)
            {
                return Results.Ok(imported);
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // A catalogue that can't be read is no reason to fail the lookup: the live API may still answer. The
            // exception's type and SQLSTATE only: its message can quote the query's parameters.
            LogCatalogueFailure(logger, ex.GetType().Name, (ex as PostgresException)?.SqlState, null);
        }

        try
        {
            var match = await off.FindAsync(gtin, cancellationToken).ConfigureAwait(false);
            return match is null ? Results.NotFound() : Results.Ok(match);
        }
        catch (OpenFoodFactsBudgetExhaustedException)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Open Food Facts lookups are busy. Try again later.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Status only is logged: the response may echo the barcode.
            LogOffFailure(logger, (ex as HttpRequestException)?.StatusCode, null);
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Open Food Facts lookup is unavailable.");
        }
    }

    private static async Task<IResult> UsdaAsync(string code, UsdaBrandedClient usda, ILogger<UsdaBrandedClient> logger, CancellationToken cancellationToken)
    {
        var gtin = Gtin.Normalize(code);
        if (gtin is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Not a valid barcode."] });
        }

        if (!usda.IsConfigured)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "USDA lookup is not configured.");
        }

        try
        {
            var match = await usda.FindAsync(gtin, cancellationToken).ConfigureAwait(false);
            return match is null ? Results.NotFound() : Results.Ok(match);
        }
        catch (UsdaBudgetExhaustedException)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "USDA lookups are busy. Try again later.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // A refused or failed request, an unreadable body, or the client's own timeout (not the caller giving
            // up). Status only is logged: the request carries the key and the response may echo the barcode.
            LogUsdaFailure(logger, (ex as HttpRequestException)?.StatusCode, null);
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "USDA lookup is unavailable.");
        }
    }
}
