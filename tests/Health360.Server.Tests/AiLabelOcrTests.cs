using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.Domain.Photos;
using Health360.Server.Ai;
using Health360.Server.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.Server.Tests;

/// <summary>
/// <c>POST /ai/label-ocr</c> against recorded Messages API responses (PLAN.md §5: no live calls in CI). The photo is
/// stripped again on the server, goes to Claude only with <c>photo_ai</c> consent, and the label checks come from
/// Domain, not from the model.
/// </summary>
public sealed class AiLabelOcrTests
{
    private static readonly Guid UserA = Guid.Parse("018f0000-0000-7000-8000-00000000000a");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A cereal label whose two columns agree: 3/4 cup (30 g), 120 kcal; 400 kcal per 100 g.
    private static object Cereal(double servingKcal = 120) => new
    {
        readable = true,
        productName = "Oat Crunch",
        servingSizeText = "3/4 cup (30g)",
        servingSize = 30,
        servingSizeUnit = "g",
        perServing = Values(servingKcal, protein: 3, carbohydrate: 24, fat: 1.5, fiber: 3),
        per100 = Values(400, protein: 10, carbohydrate: 80, fat: 5, fiber: 10),
        per100Unit = "g",
        allergens = new[] { "Wheat", "Milk" },
    };

    private static object Values(double kcal, double protein, double carbohydrate, double fat, double fiber) => new
    {
        energyKcal = kcal,
        energyKj = (double?)null,
        protein,
        carbohydrate,
        fat,
        fiber,
        sugarAlcohols = (double?)null,
        alcohol = (double?)null,
        organicAcids = (double?)null,
    };

    private static object Unreadable() => new
    {
        readable = false,
        productName = (string?)null,
        servingSizeText = (string?)null,
        servingSize = (double?)null,
        servingSizeUnit = (string?)null,
        perServing = (object?)null,
        per100 = (object?)null,
        per100Unit = (string?)null,
        allergens = Array.Empty<string>(),
    };

    private static object Photo(byte[]? jpeg = null) => new { image = Convert.ToBase64String(jpeg ?? Jpegs.Plain()) };

    [Fact]
    public async Task Returns_the_reading_with_no_issues_when_the_label_adds_up()
    {
        var consents = new FakeAiConsents();
        await using var factory = new ServerFactory { Consents = consents };
        factory.Anthropic.ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<LabelOcrResponse>(Ct);
        Assert.True(body!.Reading.Readable);
        Assert.Equal("3/4 cup (30g)", body.Reading.ServingSizeText);
        Assert.Equal(30, body.Reading.ServingSize);
        Assert.Equal(120, body.Reading.PerServing!.EnergyKcal);
        Assert.Equal(400, body.Reading.Per100!.EnergyKcal);
        Assert.Equal(["Wheat", "Milk"], body.Reading.Allergens);
        Assert.Empty(body.Issues);
        Assert.Equal("claude-opus-5-5", body.Model);
        Assert.Equal(new AiUsage(100, 20), body.Usage);
        Assert.Equal([UserA], consents.Asked);
    }

    [Fact]
    public async Task Points_at_misread_fields_with_the_Domain_label_checks()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        // 120 kcal read as 420: the macros can't supply it, and the columns no longer agree.
        factory.Anthropic.ReplyJson(Cereal(servingKcal: 420));
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<LabelOcrResponse>(Ct);
        // The value is passed on as read; the checks only make it suspect.
        Assert.Equal(420, body!.Reading.PerServing!.EnergyKcal);
        var expected = LabelChecks.Check(body.Reading.ToReading());
        Assert.Equal(expected.Count, body.Issues.Count);
        Assert.Contains(body.Issues, i => i.Kind == LabelIssueKind.EnergyDoesNotMatchMacros && i.Column == LabelColumn.PerServing);
        var columns = Assert.Single(body.Issues, i => i.Kind == LabelIssueKind.ColumnsDisagree);
        Assert.Equal([LabelField.EnergyKcal, LabelField.ServingSize], columns.Fields);
    }

    [Fact]
    public async Task An_unreadable_photo_comes_back_empty_without_issues()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        factory.Anthropic.ReplyJson(Unreadable());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<LabelOcrResponse>(Ct);
        Assert.False(body!.Reading.Readable);
        Assert.Null(body.Reading.PerServing);
        Assert.Empty(body.Issues);
    }

    [Fact]
    public async Task Sends_the_photo_then_the_prompt_with_the_schema_from_Contracts()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        factory.Anthropic.ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(Jpegs.Plain()), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var request = Assert.Single(factory.Anthropic.Requests);
        var body = request.Body;
        Assert.Equal("claude-opus-5-5", (string?)body["model"]);
        Assert.Equal("default", (string?)body["fallbacks"]);
        Assert.Contains("server-side-fallback-2026-07-01", request.Headers["anthropic-beta"], StringComparison.Ordinal);
        Assert.Equal("low", (string?)body["output_config"]!["effort"]);
        Assert.True(JsonNode.DeepEquals(
            StructuredOutputSchema.For(AiJsonContext.Default.LabelOcrOutput),
            body["output_config"]!["format"]!["schema"]));
        Assert.False(body.ContainsKey("temperature"));
        Assert.False(body.ContainsKey("top_p"));
        Assert.False(body.ContainsKey("top_k"));

        var content = Assert.Single(body["messages"]!.AsArray())!["content"]!.AsArray();
        Assert.Equal(2, content.Count);
        Assert.Equal("image", (string?)content[0]!["type"]);
        Assert.Equal("base64", (string?)content[0]!["source"]!["type"]);
        Assert.Equal("image/jpeg", (string?)content[0]!["source"]!["media_type"]);
        Assert.Equal("text", (string?)content[1]!["type"]);

        // What reaches Claude is the photo as the device sent it, with no metadata.
        var sent = Convert.FromBase64String((string)content[0]!["source"]!["data"]!);
        Assert.Equal(Jpegs.Plain(), sent);
        Assert.True(JpegMetadata.IsStripped(sent));
    }

    [Fact]
    public async Task Sends_nothing_to_Claude_without_photo_ai_consent()
    {
        var consents = new FakeAiConsents { PhotoAi = false };
        await using var factory = new ServerFactory { Consents = consents };
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("consent_required", await ErrorCode(response));
        Assert.Equal([UserA], consents.Asked);
        Assert.Empty(factory.Anthropic.Requests);
    }

    public static TheoryData<string> BadPhotos => new()
    {
        "",
        "not base64!",
        Convert.ToBase64String("GIF89a"u8.ToArray()),
        // A JPEG with its end cut off.
        Convert.ToBase64String(Jpegs.Plain()[..^2]),
        // Metadata the device should have stripped: GPS, and an orientation the pixels depend on.
        Convert.ToBase64String(Jpegs.WithGps()),
        Convert.ToBase64String(Jpegs.WithGps(orientation: 6)),
        // An orientation tag too short to read is metadata all the same.
        Convert.ToBase64String(Jpegs.WithBrokenExif()),
        // The Messages API measures its 5 MB limit on the base64 text, so this is a character over it.
        Base64Over(LabelOcrRequestValidator.MaxImageBase64Chars),
    };

    // A stripped JPEG padded inside its entropy-coded data, so its base64 is just over (or at) the limit.
    private static string Base64Over(int chars)
    {
        var bytes = (chars / 4 * 3) + 3;
        var plain = Jpegs.Plain();
        return Convert.ToBase64String([.. plain[..^2], .. new byte[bytes - plain.Length], 0xFF, 0xD9]);
    }

    [Fact]
    public void The_size_limit_is_on_the_base64_text()
    {
        Assert.Equal(5 * 1024 * 1024, LabelOcrRequestValidator.MaxImageBase64Chars);
        Assert.True(Base64Over(LabelOcrRequestValidator.MaxImageBase64Chars).Length > LabelOcrRequestValidator.MaxImageBase64Chars);
    }

    [Theory]
    [MemberData(nameof(BadPhotos))]
    public async Task Refuses_anything_but_a_stripped_JPEG_before_any_call(string image)
    {
        var consents = new FakeAiConsents();
        await using var factory = new ServerFactory { Consents = consents };
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", new { image }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(consents.Asked);
        Assert.Empty(factory.Anthropic.Requests);
    }

    [Fact]
    public async Task Repairs_an_invalid_reading_once_and_sends_the_photo_again()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        var missingUnit = new
        {
            readable = true,
            productName = (string?)null,
            servingSizeText = "1 cup",
            servingSize = 240,
            servingSizeUnit = (string?)null,
            perServing = Values(100, 1, 20, 1, 0),
            per100 = (object?)null,
            per100Unit = (string?)null,
            allergens = Array.Empty<string>(),
        };
        factory.Anthropic.ReplyJson(missingUnit).ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var requests = factory.Anthropic.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        var repair = Assert.Single(requests[1].Body["messages"]!.AsArray())!["content"]!.AsArray();
        Assert.Equal("image", (string?)repair[0]!["type"]);
        Assert.Equal((string?)requests[0].Body["messages"]![0]!["content"]![0]!["source"]!["data"], (string?)repair[0]!["source"]!["data"]);
        Assert.Contains("'Serving Size Unit' must say whether", (string?)repair[1]!["text"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_photo_is_never_resent_by_the_SDKs_own_retries()
    {
        // The SDK would retry a 500 without the consent being checked again; a photo request makes one attempt.
        await using var factory = new ServerFactory { Consents = new FakeAiConsents(), AnthropicMaxRetries = 2 };
        factory.Anthropic.Status(HttpStatusCode.InternalServerError, "api_error").ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Single(factory.Anthropic.Requests);
    }

    [Fact]
    public async Task A_consent_withdrawn_before_the_repair_stops_the_photo_being_sent_again()
    {
        var consents = new FakeAiConsents();
        consents.Next.Enqueue(true);
        consents.Next.Enqueue(false);
        await using var factory = new ServerFactory { Consents = consents };
        var missingUnit = new
        {
            readable = true,
            productName = (string?)null,
            servingSizeText = "1 cup",
            servingSize = 240,
            servingSizeUnit = (string?)null,
            perServing = Values(100, 1, 20, 1, 0),
            per100 = (object?)null,
            per100Unit = (string?)null,
            allergens = Array.Empty<string>(),
        };
        factory.Anthropic.ReplyJson(missingUnit).ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("consent_required", (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["error"]!.GetValue<string>());
        Assert.Single(factory.Anthropic.Requests);
        Assert.Equal(2, consents.Asked.Count);
    }

    [Fact]
    public async Task Never_logs_what_was_read()
    {
        const string Secret = "Secret Brand Granola";
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        var invalid = new
        {
            readable = false,
            productName = Secret,
            servingSizeText = (string?)null,
            servingSize = (double?)null,
            servingSizeUnit = (string?)null,
            perServing = (object?)null,
            per100 = (object?)null,
            per100Unit = (string?)null,
            allergens = Array.Empty<string>(),
        };
        factory.Anthropic.ReplyJson(invalid).ReplyJson(invalid);
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("invalid_output", await ErrorCode(response));
        Assert.Contains(factory.Logs.Messages, m => m.Contains("failed Readable:", StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Logs.Messages, m => m.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Logs.Messages, m => m.Contains("nutrition label", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("refusal", HttpStatusCode.UnprocessableEntity, "refused")]
    [InlineData("max_tokens", HttpStatusCode.BadGateway, "truncated")]
    public async Task Checks_the_stop_reason_before_parsing(string stopReason, HttpStatusCode status, string error)
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        factory.Anthropic.Reply(System.Text.Json.JsonSerializer.Serialize(Cereal()), stopReason);
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(error, await ErrorCode(response));
    }

    [Fact]
    public async Task Answers_503_without_an_API_key()
    {
        await using var factory = new ServerFactory { AnthropicApiKey = null, Consents = new FakeAiConsents() };
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("not_configured", await ErrorCode(response));
    }

    [Fact]
    public async Task Requires_a_signed_in_user()
    {
        var consents = new FakeAiConsents();
        await using var factory = new ServerFactory { Consents = consents };
        using var client = factory.CreateClient(token: null);

        using var response = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(consents.Asked);
        Assert.Empty(factory.Anthropic.Requests);
    }

    [Fact]
    public async Task Counts_against_the_per_user_AI_limit()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents(), AiRequestsPerUserPerHour = 1 };
        factory.Anthropic.ReplyJson(Cereal());
        using var client = factory.CreateClient(TestTokens.User(UserA));

        using var first = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);
        using var second = await client.PostAsJsonAsync("/ai/label-ocr", Photo(), Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Single(factory.Anthropic.Requests);
    }

    /// <summary>The eval runner calls the reader directly, without the endpoint: it still sends only stripped photos.</summary>
    [Fact]
    public async Task The_reader_the_evals_use_reads_a_stripped_photo_and_refuses_one_with_metadata()
    {
        await using var factory = new ServerFactory { Consents = new FakeAiConsents() };
        factory.Anthropic.ReplyJson(Cereal(servingKcal: 210));
        var reader = factory.Services.GetRequiredService<LabelOcrReader>();

        var result = await reader.ReadAsync(Jpegs.Plain(), null, Ct);

        Assert.Equal(ClaudeOutcome.Ok, result.Outcome);
        Assert.Equal(210, result.Response!.Reading.PerServing!.EnergyKcal);
        Assert.Contains(result.Response.Issues, i => i.Kind == LabelIssueKind.EnergyDoesNotMatchMacros);
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadAsync(Jpegs.WithGps(), null, Ct));
        Assert.Single(factory.Anthropic.Requests);
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Ct))?["error"];
}
