using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.Domain.Photos;
using Health360.LocalDb.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.LocalDb.Tests;

/// <summary>
/// Reading a label photo through <c>POST ai/label-ocr</c>: only a stripped, upright photo is sent, as the signed-in
/// owner; the answer is read as strictly as the server reads Claude's; and every failure is a status, not a throw.
/// </summary>
public sealed class LabelReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // As Health360.Server writes it: Results.Ok with ASP.NET Core's web defaults (camelCase, enums as numbers).
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly LabelOcrOutput Cereal = new(
        true, "Oat Crunch", "3/4 cup (30g)", 30, "g",
        new LabelOcrValues(120, 502, 3, 24, 1.5, 3, null, null, null),
        new LabelOcrValues(400, 1674, 10, 80, 5, 10, null, null, null), "g", ["Wheat"]);

    private static readonly LabelIssue Misread = new(LabelIssueKind.EnergyDoesNotMatchMacros, LabelColumn.PerServing,
        [LabelField.EnergyKcal, LabelField.Protein, LabelField.Carbohydrate, LabelField.Fat]);

    private static string ServerJson(LabelOcrOutput reading, params LabelIssue[] issues) =>
        JsonSerializer.Serialize(new LabelOcrResponse(reading, issues, "claude-test", new AiUsage(1500, 200)), Web);

    private static (ApiLabelReader Reader, FakeApi Server, FixedSession Session) Create()
    {
        var server = new FakeApi();
        var http = new HttpClient(server) { BaseAddress = ApiClient.BaseAddress(new Uri("http://127.0.0.1:5080")) };
        var session = new FixedSession(new SessionToken("user-a", "user-token"));
        var api = new ApiClient(http, session, new MemoryOwnerStore { Owner = "user-a" });
        return (new ApiLabelReader(api), server, session);
    }

    [Fact]
    public async Task Sends_the_stripped_photo_as_the_owner_and_reads_the_values_and_issues()
    {
        var (reader, server, _) = Create();
        server.Reply(HttpStatusCode.OK, ServerJson(Cereal, Misread));
        var photo = LabelPhoto.Prepare(Jpegs.WithGps())!;

        var result = await reader.ReadAsync(photo, Ct);

        var request = Assert.Single(server.Requests);
        Assert.Equal(("POST /ai/label-ocr", "Bearer user-token"), request);
        var body = JsonNode.Parse(server.Bodies[0]!)!.AsObject();
        Assert.Equal(["image"], body.Select(p => p.Key));
        var sent = Convert.FromBase64String(body["image"]!.GetValue<string>());
        Assert.Equal(photo, sent);
        Assert.True(JpegMetadata.IsStripped(sent));
        Assert.DoesNotContain("GPS", System.Text.Encoding.Latin1.GetString(sent), StringComparison.Ordinal);

        Assert.Equal(LabelReadStatus.Read, result.Status);
        Assert.Equal(Cereal.Per100, result.Reading!.Per100);
        Assert.Equal(["Wheat"], result.Reading.Allergens);
        var issue = Assert.Single(result.Issues);
        Assert.Equal((Misread.Kind, Misread.Column), (issue.Kind, issue.Column));
        Assert.Equal(Misread.Fields, issue.Fields);
    }

    [Fact]
    public async Task A_photo_that_still_carries_metadata_or_is_not_a_jpeg_is_never_sent()
    {
        var (reader, server, _) = Create();

        Assert.Equal(LabelReadStatus.UnusablePhoto, (await reader.ReadAsync(Jpegs.WithGps(), Ct)).Status);
        Assert.Equal(LabelReadStatus.UnusablePhoto, (await reader.ReadAsync("GIF89a"u8.ToArray(), Ct)).Status);
        Assert.Equal(LabelReadStatus.UnusablePhoto, (await reader.ReadAsync([], Ct)).Status);

        Assert.Empty(server.Requests);
    }

    [Fact]
    public void Preparing_strips_the_photo_and_refuses_one_stored_sideways_or_too_large()
    {
        var prepared = LabelPhoto.Prepare(Jpegs.WithGps());
        Assert.NotNull(prepared);
        Assert.True(JpegMetadata.IsStripped(prepared));

        // Stripping drops the orientation tag the pixels depend on, so a sideways photo would arrive sideways.
        Assert.Null(LabelPhoto.Prepare(Jpegs.Rotated()));
        Assert.Null(LabelPhoto.Prepare(null));
        Assert.Null(LabelPhoto.Prepare([0xFF, 0xD8, 0xFF]));

        // The API's limit is on the base64 text: 3 bytes become 4 characters.
        var limitBytes = LabelOcrRequestValidator.MaxImageBase64Chars / 4 * 3;
        Assert.NotNull(LabelPhoto.Prepare(Padded(limitBytes)));
        Assert.Null(LabelPhoto.Prepare(Padded(limitBytes + 1)));
    }

    // A stripped JPEG of exactly the given size: its entropy-coded data is padded with bytes a decoder skips.
    private static byte[] Padded(int size)
    {
        var jpeg = Jpegs.Stripped();
        var padding = size - jpeg.Length;
        return [.. jpeg[..^2], .. Enumerable.Repeat((byte)0x00, padding), 0xFF, 0xD9];
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, LabelReadStatus.ConsentRequired)]
    [InlineData(HttpStatusCode.UnprocessableEntity, LabelReadStatus.Refused)]
    [InlineData(HttpStatusCode.BadRequest, LabelReadStatus.UnusablePhoto)]
    [InlineData(HttpStatusCode.TooManyRequests, LabelReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LabelReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.BadGateway, LabelReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, LabelReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, LabelReadStatus.Unavailable)]
    public async Task Each_answer_is_a_status_not_a_throw(HttpStatusCode code, LabelReadStatus expected)
    {
        var (reader, server, session) = Create();
        server.Reply(code, """{"error":"x"}""");

        Assert.Equal(expected, (await reader.ReadAsync(LabelPhoto.Prepare(Jpegs.WithGps())!, Ct)).Status);
        // A refused token doesn't sign anyone out.
        Assert.NotNull(session.Token);
    }

    [Fact]
    public async Task Offline_timed_out_and_signed_out_are_statuses_and_signed_out_sends_nothing()
    {
        var (reader, server, session) = Create();
        var photo = LabelPhoto.Prepare(Jpegs.WithGps())!;

        server.Fail();
        Assert.Equal(LabelReadStatus.Unavailable, (await reader.ReadAsync(photo, Ct)).Status);
        server.TimeOut();
        Assert.Equal(LabelReadStatus.Unavailable, (await reader.ReadAsync(photo, Ct)).Status);

        session.Token = null;
        Assert.Equal(LabelReadStatus.SignedOut, (await reader.ReadAsync(photo, Ct)).Status);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public void An_unreadable_photo_is_no_label()
    {
        var unreadable = new LabelOcrOutput(false, null, null, null, null, null, null, null, []);
        Assert.Equal(LabelReadStatus.NoLabel, ApiLabelReader.Parse(ServerJson(unreadable)).Status);
    }

    public static TheoryData<string, string> Unusable => new()
    {
        { "empty", "" },
        { "not JSON", "<html>captive portal</html>" },
        { "a negative value", ServerJson(Cereal with { PerServing = Cereal.PerServing! with { Fat = -1 } }) },
        { "a unit the form can't take", ServerJson(Cereal with { Per100Unit = "oz" }) },
        { "values for an unreadable photo", ServerJson(new LabelOcrOutput(false, null, null, null, null, Cereal.PerServing, null, null, [])) },
        { "an unknown issue", ServerJson(Cereal).Replace("\"issues\":[]", "\"issues\":[{\"kind\":99,\"column\":0,\"fields\":[0]}]", StringComparison.Ordinal) },
        { "an unknown field", ServerJson(Cereal).Replace("\"issues\":[]", "\"issues\":[{\"kind\":0,\"column\":0,\"fields\":[42]}]", StringComparison.Ordinal) },
        { "a number as text", ServerJson(Cereal).Replace("\"servingSize\":30", "\"servingSize\":\"30\"", StringComparison.Ordinal) },
        { "no reading", """{"reading":null,"issues":[],"model":"m","usage":{"inputTokens":1,"outputTokens":1}}""" },
    };

    [Theory]
    [MemberData(nameof(Unusable))]
    public void An_answer_the_app_cannot_trust_is_unavailable(string because, string body)
    {
        Assert.Equal(LabelReadStatus.Unavailable, ApiLabelReader.Parse(body).Status);
        Assert.False(string.IsNullOrEmpty(because));
    }

    [Fact]
    public void A_field_a_newer_server_adds_is_ignored()
    {
        var body = JsonNode.Parse(ServerJson(Cereal))!.AsObject();
        body["confidence"] = 0.9;
        Assert.Equal(LabelReadStatus.Read, ApiLabelReader.Parse(body.ToJsonString()).Status);
    }

    [Fact]
    public void The_result_keeps_its_values_out_of_its_text()
    {
        var result = ApiLabelReader.Parse(ServerJson(Cereal, Misread));
        var text = result.ToString();
        Assert.DoesNotContain("Oat", text, StringComparison.Ordinal);
        Assert.DoesNotContain("120", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_API_client_registers_a_label_reader_with_its_own_longer_timeout()
    {
        var services = new ServiceCollection()
            .AddSingleton(new ApiEndpoint(new Uri("http://127.0.0.1:5080")))
            .AddSingleton<ISupabaseSession>(new FixedSession(new SessionToken("user-a", "user-token")))
            .AddSingleton<IDatabaseOwnerStore>(new MemoryOwnerStore { Owner = "user-a" })
            .AddApiClient();

        var provider = services.BuildServiceProvider();
        await using (provider)
        {
            Assert.IsType<ApiLabelReader>(provider.GetRequiredService<ILabelReader>());
            Assert.True(LocalDbServices.AiRequestTimeout > LocalDbServices.ApiRequestTimeout);
        }
    }
}
