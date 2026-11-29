namespace Health360.LocalDb.Tests;

/// <summary>
/// Tokens go only to HTTPS addresses, or plain HTTP to this machine (the local stack). Windows has no platform rule
/// against remote cleartext, so the app enforces it; the MAUI build checks the same rule (EndpointCheck.targets).
/// </summary>
public sealed class EndpointPolicyTests
{
    private static Uri Same(Uri uri) => uri;

    [Theory]
    [InlineData("http://127.0.0.1:54321")]
    [InlineData("http://localhost:5080")]
    [InlineData("HTTP://LOCALHOST:5080/")]
    [InlineData("http://[::1]:8080")]
    [InlineData("https://abc.supabase.co")]
    [InlineData("https://api.example.test/health360/")]
    public void HTTPS_anywhere_and_plain_HTTP_to_this_machine_are_allowed(string url) =>
        Assert.NotNull(EndpointPolicy.Parse(url));

    [Theory]
    [InlineData("http://my-server:5080")]
    [InlineData("http://192.168.1.5:5080")]
    // The emulator's address for the host computer is an ordinary private address on a real device.
    [InlineData("http://10.0.2.2:5080")]
    [InlineData("http://127.0.0.1.example.test")]
    // Malformed: the build's check refuses these too (EndpointCheck.targets uses the same System.Uri rule).
    [InlineData("https://api.example.test:bad")]
    [InlineData("http://127.999.0.1")]
    [InlineData("https://user:password@api.example.test")]
    [InlineData("ftp://api.example.test")]
    [InlineData("api.example.test")]
    [InlineData("")]
    [InlineData(null)]
    public void Plain_HTTP_to_another_machine_or_anything_unreadable_is_refused(string? url) =>
        Assert.Null(EndpointPolicy.Parse(url));

    [Fact]
    public void Allowed_settings_are_used_after_the_device_rewrite()
    {
        var (sync, api) = EndpointPolicy.FromSettings(
            "http://127.0.0.1:54321", "anon", "http://127.0.0.1:8080", "http://127.0.0.1:5080",
            uri => new UriBuilder(uri) { Host = "10.0.2.2" }.Uri);

        Assert.Equal(
            ("http://10.0.2.2:54321/", "anon", "http://10.0.2.2:8080/", "http://10.0.2.2:5080/"),
            (sync.SupabaseUrl.AbsoluteUri, sync.SupabaseApiKey, sync.PowerSyncUrl.AbsoluteUri, api.BaseUrl.AbsoluteUri));
    }

    [Theory]
    [InlineData("http://supabase.example.test", "https://p.example.test", "https://a.example.test")]
    [InlineData("https://s.example.test", "http://powersync.example.test", "https://a.example.test")]
    [InlineData("https://s.example.test", "https://p.example.test", "http://api.example.test")]
    [InlineData("https://s.example.test", "https://p.example.test", "")]
    public void One_refused_address_leaves_the_build_unconnected_so_no_token_is_sent(string supabase, string powerSync, string api)
    {
        var (sync, endpoint) = EndpointPolicy.FromSettings(supabase, "anon", powerSync, api, Same);

        Assert.Equal(
            (EndpointPolicy.Unconfigured, "", EndpointPolicy.Unconfigured, EndpointPolicy.Unconfigured),
            (sync.SupabaseUrl, sync.SupabaseApiKey, sync.PowerSyncUrl, endpoint.BaseUrl));
        // The stand-in itself never reaches a server: the .invalid name doesn't resolve (RFC 2606).
        Assert.EndsWith(".invalid", EndpointPolicy.Unconfigured.Host, StringComparison.Ordinal);
    }
}
