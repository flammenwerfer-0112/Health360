using Anthropic.Models.Beta.Messages;
using Health360.Contracts.Ai;
using Health360.Domain.Photos;
using Health360.Domain.Units;
using Health360.Server.Ai;
using Health360.Server.Auth;

namespace Health360.Server.Endpoints;

/// <summary>
/// AI endpoints. Claude is called from here only, so the API key never reaches a client. The model
/// proposes text; anything the code can compute (here, the weight in kg) is computed by the code.
/// </summary>
public static class AiEndpoints
{
    private const string HelloSystem =
        "You write one short, friendly greeting and one general wellness tip for a fitness app. " +
        "This is a wellness app, not a medical device: never diagnose, and never suggest doses of anything. " +
        "Do not state or estimate any numbers; the app computes all figures itself.";

    private static readonly AiHelloRequestValidator RequestValidator = new();
    private static readonly AiHelloOutputValidator OutputValidator = new();
    private static readonly LabelOcrRequestValidator LabelRequestValidator = new();

    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/ai/hello", HelloAsync).RequireRateLimiting(AiServices.RateLimitPolicy);
        app.MapPost("/ai/label-ocr", LabelOcrAsync).RequireRateLimiting(AiServices.RateLimitPolicy);
        return app;
    }

    /// <summary>
    /// Reads a label photo. The photo must arrive already stripped of metadata, and goes to Claude only with the
    /// user's <c>photo_ai</c> consent. Claude proposes the values; the label checks, in Domain, say
    /// which look misread. Nothing is stored: the device saves the food once the user has confirmed it.
    /// </summary>
    private static async Task<IResult> LabelOcrAsync(
        LabelOcrRequest request,
        SignedInUser user,
        IAiConsents consents,
        LabelOcrReader reader,
        CancellationToken cancellationToken)
    {
        var validation = await LabelRequestValidator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        // Fails closed: the device turns the photo upright and strips it, so anything but a well-formed JPEG with no
        // metadata left is refused, not passed on. Nothing then reaches Claude that a strip would have removed, and
        // there is no orientation tag, readable or not, that the pixels depend on.
        var jpeg = LabelOcrRequestValidator.Decode(request.Image);
        if (jpeg is null || !JpegMetadata.IsStripped(jpeg))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["image"] = ["The photo must be a JPEG turned upright and stripped of its metadata."],
            });
        }

        if (!await consents.HasPhotoAiAsync(user, cancellationToken).ConfigureAwait(false))
        {
            return Error("consent_required", StatusCodes.Status403Forbidden);
        }

        // A withdrawal that lands while the first answer is checked stops the photo being sent again.
        var result = await reader.ReadAsync(jpeg, ct => consents.HasPhotoAiAsync(user, ct), cancellationToken).ConfigureAwait(false);
        return result.Outcome == ClaudeOutcome.Ok ? Results.Ok(result.Response) : Failure(result.Outcome);
    }

    private static async Task<IResult> HelloAsync(AiHelloRequest request, StructuredClaude claude, CancellationToken cancellationToken)
    {
        var validation = await RequestValidator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        var weight = Quantity.Create(QuantityKind.BodyWeight, request.Weight, Unit.Parse(request.WeightUnit));

        var result = await claude.GenerateAsync(
            new ClaudeRequest(HelloSystem, "Greet someone who just set up their health tracker.", Effort.Low),
            AiJsonContext.Default.AiHelloOutput,
            OutputValidator,
            cancellationToken).ConfigureAwait(false);

        return result.Outcome == ClaudeOutcome.Ok
            ? Results.Ok(new AiHelloResponse(result.Value!, weight.Canonical, result.Model!, result.Usage))
            : Failure(result.Outcome);
    }

    private static IResult Failure(ClaudeOutcome outcome) =>
        outcome switch
        {
            ClaudeOutcome.NotConfigured => Error("not_configured", StatusCodes.Status503ServiceUnavailable),
            ClaudeOutcome.Refused => Error("refused", StatusCodes.Status422UnprocessableEntity),
            ClaudeOutcome.Truncated => Error("truncated", StatusCodes.Status502BadGateway),
            ClaudeOutcome.Invalid => Error("invalid_output", StatusCodes.Status502BadGateway),
            ClaudeOutcome.RateLimited => Error("rate_limited", StatusCodes.Status429TooManyRequests),
            ClaudeOutcome.Withdrawn => Error("consent_required", StatusCodes.Status403Forbidden),
            _ => Error("upstream_error", StatusCodes.Status502BadGateway),
        };

    private static IResult Error(string code, int status) => Results.Json(new { error = code }, statusCode: status);
}
