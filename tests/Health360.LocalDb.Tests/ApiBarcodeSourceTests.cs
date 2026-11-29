using System.Net;
using System.Text;
using System.Text.Json;
using Health360.Contracts.Nutrition;
using Health360.Domain.Nutrition;
using Health360.LocalDb.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Health360.LocalDb.Tests;

/// <summary>
/// The API client and the barcode steps that call <c>/foods/barcode/{code}/off</c> and <c>/usda</c>: who the request
/// is sent as, what each answer means for the chain, and that an answer for anything but the code asked is not used.
/// </summary>
public sealed class ApiBarcodeSourceTests
{
    private const string Gtin14 = "00036000291452";
    private const string OtherGtin14 = "04006381333931";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BarcodeMatch Match(BarcodeSource source, string gtin = Gtin14, FoodBasis basis = FoodBasis.Volume) =>
        new(source, "off-1", gtin, "Oat drink", "Oat Co", basis, 46, 1, 6.5, 1.5, 250);

    // As Health360.Server writes it: Results.Ok with ASP.NET Core's web defaults (camelCase, enums as numbers).
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string ServerJson(BarcodeMatch match) => JsonSerializer.Serialize(match, Web);

    private static (ApiClient Api, Api Server, FixedSession Session, MemoryOwnerStore Owner) Create(string baseUrl = "http://127.0.0.1:5080")
    {
        var server = new Api();
        var http = new HttpClient(server) { BaseAddress = ApiClient.BaseAddress(new Uri(baseUrl)) };
        var session = new FixedSession(new SessionToken("user-a", "user-token"));
        var owner = new MemoryOwnerStore { Owner = "user-a" };
        return (new ApiClient(http, session, owner), server, session, owner);
    }

    [Fact]
    public async Task Each_source_asks_its_own_endpoint_as_the_signed_in_owner_and_reads_the_match()
    {
        var (api, server, _, _) = Create();
        var off = ApiBarcodeSource.OpenFoodFacts(api);
        var usda = ApiBarcodeSource.UsdaBranded(api);
        server.Reply(HttpStatusCode.OK, ServerJson(Match(BarcodeSource.OpenFoodFacts)));
        server.Reply(HttpStatusCode.OK, ServerJson(Match(BarcodeSource.UsdaBranded, basis: FoodBasis.Mass)));

        var fromOff = await off.FindAsync(Gtin14, Ct);
        var fromUsda = await usda.FindAsync(Gtin14, Ct);

        Assert.Equal((BarcodeSource.OpenFoodFacts, BarcodeSource.UsdaBranded), (off.Source, usda.Source));
        Assert.Equal(
            ["GET /foods/barcode/00036000291452/off", "GET /foods/barcode/00036000291452/usda"],
            server.Requests.Select(r => r.Line));
        Assert.All(server.Requests, r => Assert.Equal("Bearer user-token", r.Authorization));
        Assert.Equal(BarcodeStepStatus.Found, fromOff.Status);
        Assert.Equal(Match(BarcodeSource.OpenFoodFacts), fromOff.Match);
        Assert.Equal(Match(BarcodeSource.UsdaBranded, basis: FoodBasis.Mass), fromUsda.Match);
    }

    [Fact]
    public async Task An_API_under_a_path_prefix_keeps_its_prefix()
    {
        var (api, server, _, _) = Create("https://api.example.test/health360");
        server.Reply(HttpStatusCode.NotFound, "");

        await ApiBarcodeSource.OpenFoodFacts(api).FindAsync(Gtin14, Ct);

        Assert.Equal("GET /health360/foods/barcode/00036000291452/off", Assert.Single(server.Requests).Line);
    }

    [Fact]
    public async Task A_404_is_not_found_and_every_failure_is_unavailable_not_thrown()
    {
        var (api, server, _, _) = Create();
        var off = ApiBarcodeSource.OpenFoodFacts(api);

        server.Reply(HttpStatusCode.NotFound, "");
        Assert.Equal(BarcodeStepResult.NotFound, await off.FindAsync(Gtin14, Ct));

        // Token refused, rate limited, Auth or the source busy, upstream failed, a request the API calls bad.
        foreach (var status in new[]
        {
            HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.BadGateway, HttpStatusCode.BadRequest,
        })
        {
            server.Reply(status, """{"title":"nope"}""");
            Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
        }

        server.Fail();
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
        server.TimeOut();
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
        server.Reply(HttpStatusCode.OK, "<html>captive portal</html>");
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
    }

    [Fact]
    public async Task The_client_reports_what_the_API_answered_without_acting_on_it()
    {
        var (api, server, session, _) = Create();
        server.Reply(HttpStatusCode.Unauthorized, "");
        server.Reply(HttpStatusCode.TooManyRequests, "");

        Assert.Equal(ApiResponse.Of(ApiStatus.Unauthorized, HttpStatusCode.Unauthorized), await api.GetAsync("me", Ct));
        Assert.Equal(ApiResponse.Of(ApiStatus.Failed, HttpStatusCode.TooManyRequests), await api.GetAsync("me", Ct));

        // A refused token doesn't sign anyone out: the session is the session's business.
        Assert.NotNull(session.Token);
    }

    [Fact]
    public async Task Nothing_is_sent_signed_out_or_with_a_token_that_is_not_the_database_owners()
    {
        var (api, server, session, owner) = Create();
        var off = ApiBarcodeSource.OpenFoodFacts(api);

        session.Token = null;
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
        Assert.Equal(ApiStatus.SignedOut, (await api.GetAsync("me", Ct)).Status);

        // Someone else has signed in, but the database hasn't been rebound to them yet.
        session.Token = new SessionToken("user-b", "other-token");
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));
        owner.Owner = null;
        Assert.Equal(BarcodeStepResult.Unavailable, await off.FindAsync(Gtin14, Ct));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Cancelling_the_lookup_is_thrown_not_reported_as_unavailable()
    {
        var (api, server, _, _) = Create();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        server.Reply(HttpStatusCode.OK, ServerJson(Match(BarcodeSource.OpenFoodFacts)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ApiBarcodeSource.OpenFoodFacts(api).FindAsync(Gtin14, cancelled.Token));
    }

    [Theory]
    [InlineData("0036000291452")]
    [InlineData("00036000291453")]
    [InlineData("../me")]
    public async Task Only_the_14_digit_form_of_a_valid_code_is_sent(string code)
    {
        var (api, server, _, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => ApiBarcodeSource.OpenFoodFacts(api).FindAsync(code, Ct));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public void An_answer_for_another_code_or_source_or_with_a_missing_or_unusable_field_is_not_used()
    {
        var good = Match(BarcodeSource.OpenFoodFacts);
        Assert.Equal(good, ApiBarcodeSource.Parse(ServerJson(good), BarcodeSource.OpenFoodFacts, Gtin14));
        // Enums written by name are read too.
        Assert.Equal(good, ApiBarcodeSource.Parse(
            ServerJson(good).Replace("\"source\":1", "\"source\":\"OpenFoodFacts\"", StringComparison.Ordinal)
                .Replace("\"basis\":1", "\"basis\":\"Volume\"", StringComparison.Ordinal),
            BarcodeSource.OpenFoodFacts, Gtin14));

        string?[] unusable =
        [
            null,
            "",
            "null",
            "[]",
            ServerJson(Match(BarcodeSource.UsdaBranded)),
            ServerJson(Match(BarcodeSource.OpenFoodFacts, OtherGtin14)),
            ServerJson(good with { ExternalId = "" }),
            ServerJson(good with { Protein = -1 }),
            ServerJson(good).Replace("\"basis\":1", "\"basis\":7", StringComparison.Ordinal),
            // A missing basis must not default to Mass, nor a missing source to USDA.
            ServerJson(good).Replace("\"basis\":1,", "", StringComparison.Ordinal),
            ServerJson(good).Replace("\"name\":\"Oat drink\"", "\"name\":null", StringComparison.Ordinal),
        ];
        Assert.All(unusable, body => Assert.Null(ApiBarcodeSource.Parse(body, BarcodeSource.OpenFoodFacts, Gtin14)));

        // A product listed without a name (the server sends "") is still a match, not an outage.
        Assert.Equal(good with { Name = "" }, ApiBarcodeSource.Parse(ServerJson(good with { Name = "  " }), BarcodeSource.OpenFoodFacts, Gtin14));

        // Unknown is null, not 0, and stays null.
        var sparse = good with { Brand = null, Energy = null, Protein = null, Carbohydrate = null, Fat = null, ServingSize = null };
        Assert.Equal(sparse, ApiBarcodeSource.Parse(ServerJson(sparse), BarcodeSource.OpenFoodFacts, Gtin14));
    }

    [Fact]
    public async Task The_registered_sources_reach_the_chain_in_order_and_an_unreachable_one_does_not_stop_the_next()
    {
        var directory = Path.Combine(Path.GetTempPath(), "health360-api-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var server = new Api();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new SyncEndpoints(new Uri("http://127.0.0.1:54321"), "anon", new Uri("http://127.0.0.1:8080")))
            .AddSingleton(new ApiEndpoint(new Uri("http://127.0.0.1:5080")))
            .AddSingleton<ISupabaseSession>(new FixedSession(new SessionToken("user-a", "user-token")))
            .AddSingleton<IDatabaseOwnerStore>(new MemoryOwnerStore { Owner = "user-a" })
            .AddLocalDatabase(_ => new PowerSync.Common.Client.SQLOpenOptions { DbFilename = Path.Combine(directory, "test.db") })
            .AddApiClient();
        // The test's handler in place of the network; everything else as registered.
        services.AddSingleton(provider => new ApiClient(
            new HttpClient(server) { BaseAddress = new Uri("http://127.0.0.1:5080/") },
            provider.GetRequiredService<ISupabaseSession>(),
            provider.GetRequiredService<IDatabaseOwnerStore>()));

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using (provider)
        {
            Assert.Equal(
                [BarcodeSource.OpenFoodFacts, BarcodeSource.UsdaBranded],
                provider.GetServices<IBarcodeOnlineSource>().Select(s => s.Source));
            var lookup = provider.GetRequiredService<BarcodeLookup>();
            var db = provider.GetRequiredService<PowerSync.Common.Client.PowerSyncDatabase>();
            await db.Init();

            server.Reply(HttpStatusCode.BadGateway, "");
            server.Reply(HttpStatusCode.OK, ServerJson(Match(BarcodeSource.UsdaBranded)));
            var found = await lookup.LookUpAsync("036000291452", Ct);

            Assert.Equal(BarcodeLookupStatus.Online, found.Status);
            Assert.Equal((BarcodeSource.UsdaBranded, 2), (found.Match!.Source, found.OnlineSources));
            Assert.Equal([BarcodeSource.OpenFoodFacts], found.Unreached);
            Assert.Equal(["GET /foods/barcode/00036000291452/off", "GET /foods/barcode/00036000291452/usda"], server.Requests.Select(r => r.Line));
            await db.Close();
        }

        Directory.Delete(directory, recursive: true);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080", "http://127.0.0.1:5080/")]
    [InlineData("https://api.example.test/health360", "https://api.example.test/health360/")]
    [InlineData("https://api.example.test/health360/", "https://api.example.test/health360/")]
    public void The_base_address_ends_with_a_slash(string url, string expected) =>
        Assert.Equal(expected, ApiClient.BaseAddress(new Uri(url)).AbsoluteUri);

    private sealed class Api : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> responses = new();

        public List<(string Line, string? Authorization)> Requests { get; } = [];

        public void Reply(HttpStatusCode status, string body) =>
            responses.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        public void Fail() => responses.Enqueue(() => throw new HttpRequestException("connection refused"));

        // HttpClient's own timeout surfaces as a TaskCanceledException the caller didn't ask for.
        public void TimeOut() => responses.Enqueue(() => throw new TaskCanceledException("timed out"));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(($"{request.Method} {request.RequestUri!.AbsolutePath}", request.Headers.Authorization?.ToString()));
            return Task.FromResult(responses.Dequeue()());
        }
    }
}
