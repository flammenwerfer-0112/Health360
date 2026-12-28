using Health360.Server.Ai;
using Health360.Server.Auth;
using Health360.Server.Data;
using Health360.Server.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Health360.Server.Tests;

/// <summary>
/// The settings the host checks before it starts (<c>ValidateOnStart</c>), so a misconfigured
/// deployment fails at once instead of passing /health and failing every request. Runs the same
/// registrations as Program.cs and the startup validator directly: through WebApplicationFactory, a
/// host that fails to start sometimes surfaces as ObjectDisposedException instead of the real error.
/// </summary>
public class StartupValidationTests
{
    private static readonly Dictionary<string, string?> ValidSettings = new()
    {
        ["Supabase:Url"] = TestTokens.SupabaseUrl,
        ["Supabase:ApiKey"] = TestTokens.ApiKey,
        ["ConnectionStrings:Database"] = "Host=unused.invalid",
    };

    [Fact]
    public Task Starts_with_the_required_settings() => ValidateAsync(ValidSettings);

    [Theory]
    [InlineData("ConnectionStrings:Database", "Database")]
    [InlineData("Supabase:Url", "Url")]
    [InlineData("Supabase:ApiKey", "ApiKey")]
    public async Task Refuses_to_start_without_a_required_setting(string setting, string member)
    {
        var settings = new Dictionary<string, string?>(ValidSettings) { [setting] = "" };

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => ValidateAsync(settings));

        Assert.Contains($"'{member}'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Anthropic:RequestsPerUserPerHour", "0", "RequestsPerUserPerHour")]
    [InlineData("Anthropic:RequestsPerUserPerHour", "-1", "RequestsPerUserPerHour")]
    [InlineData("Anthropic:MaxRetries", "-1", "MaxRetries")]
    public async Task Refuses_to_start_with_an_invalid_AI_setting(string setting, string value, string member)
    {
        var settings = new Dictionary<string, string?>(ValidSettings) { [setting] = value };

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => ValidateAsync(settings));

        Assert.Contains(member, error.Message, StringComparison.Ordinal);
    }

    private static async Task ValidateAsync(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSupabaseAuthentication(configuration);
        services.AddUserDatabase(configuration);
        services.AddClaude(configuration);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
    }
}
