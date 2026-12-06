using Health360.Server.Ai;
using Health360.Server.Auth;
using Health360.Server.Data;
using Health360.Server.Foods;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Health360.Server.Tests.Support;

/// <summary>The API host with a fake Supabase Auth and, optionally, a fake database.</summary>
public sealed class ServerFactory : WebApplicationFactory<Program>
{
    public FakeSupabaseAuth Auth { get; } = new();

    public FakeAnthropic Anthropic { get; } = new();

    public CapturedLogs Logs { get; } = new();

    public int AiRequestsPerUserPerHour { get; init; } = 20;

    /// <summary>The Anthropic API key; null leaves the API without one.</summary>
    public string? AnthropicApiKey { get; init; } = "test-anthropic-key";

    /// <summary>The legacy HS256 secret; null for a project that signs with asymmetric keys only.</summary>
    public string? JwtSecret { get; init; } = TestTokens.JwtSecret;

    public string ConnectionString { get; init; } = "Host=unused.invalid";

    /// <summary>Replaces the real database when set.</summary>
    public IUserDatabase? Database { get; init; }

    /// <summary>The SDK's own retries; off unless a test is about them.</summary>
    public int AnthropicMaxRetries { get; init; }

    /// <summary>Replaces the consent check, which reads the database, when set.</summary>
    public IAiConsents? Consents { get; init; }

    /// <summary>
    /// The imported Open Food Facts catalogue, which reads the database: an empty fake unless a test adds products,
    /// so barcode tests reach the recorded Open Food Facts responses.
    /// </summary>
    public FakeOpenFoodFactsCatalogue Catalogue { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Supabase:Url", TestTokens.SupabaseUrl);
        builder.UseSetting("Supabase:ApiKey", TestTokens.ApiKey);
        builder.UseSetting("Supabase:JwtSecret", JwtSecret ?? "");
        builder.UseSetting("ConnectionStrings:Database", ConnectionString);
        builder.UseSetting("Anthropic:ApiKey", AnthropicApiKey ?? "");
        builder.UseSetting("Anthropic:MaxRetries", AnthropicMaxRetries.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Anthropic:RequestsPerUserPerHour", AiRequestsPerUserPerHour.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(SupabaseSessionVerifier.HttpClientName).ConfigurePrimaryHttpMessageHandler(Auth.CreateHandler);
            services.AddHttpClient(StructuredClaude.HttpClientName).ConfigurePrimaryHttpMessageHandler(Anthropic.CreateHandler);
            if (Database is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(Database));
            }

            services.Replace(ServiceDescriptor.Singleton<IOpenFoodFactsCatalogue>(Catalogue));
            if (Consents is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(Consents));
            }
        });
    }

    public HttpClient CreateClient(string? token)
    {
        var client = CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }

        return client;
    }
}
