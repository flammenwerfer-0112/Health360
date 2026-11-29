namespace Health360.LocalDb;

/// <summary>
/// Which server addresses the app may send a user's tokens to: HTTPS anywhere, plain HTTP only to this machine (the
/// local development stack). Android also refuses remote cleartext (<c>network_security_config.xml</c>), but Windows
/// has no such rule, so the app checks for itself. The MAUI build runs <see cref="IsAllowed"/>'s rule line for line
/// (<c>EndpointCheck.targets</c>), so a build with a refused address fails before it is ever run. Keep the two in step.
/// </summary>
public static class EndpointPolicy
{
    /// <summary>
    /// Where an address that fails the rule is sent instead: a reserved name that never resolves (RFC 2606), so
    /// requests fail as "offline" (retryable, nobody signed out) and nothing leaves the device.
    /// </summary>
    public static Uri Unconfigured { get; } = new("https://unconfigured.invalid/");

    /// <summary>
    /// True for an absolute <c>https</c> address, or <c>http</c> to a loopback host (localhost, 127.0.0.0/8, ::1).
    /// Checked on the address as configured, before the Android emulator's loopback rewrite, so 10.0.2.2 (an ordinary
    /// private address on a real device) is never allowed as configured.
    /// </summary>
    public static bool IsAllowed(Uri? address) =>
        address is { IsAbsoluteUri: true }
        && string.IsNullOrEmpty(address.UserInfo)
        && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback));

    /// <summary>The address in <paramref name="text"/> when it parses and is allowed; otherwise null.</summary>
    public static Uri? Parse(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var address) && IsAllowed(address) ? address : null;

    /// <summary>
    /// The endpoints from the build's settings. When any of the three addresses is missing, malformed or not allowed,
    /// none is used: every address becomes <see cref="Unconfigured"/> and the key is blank, so sign-in reports the
    /// build as not connected to a server and no token is sent anywhere.
    /// </summary>
    /// <param name="supabaseUrl">The Supabase project URL as built.</param>
    /// <param name="supabaseApiKey">The publishable (anon) key.</param>
    /// <param name="powerSyncUrl">The PowerSync service URL as built.</param>
    /// <param name="apiUrl">The API's address as built.</param>
    /// <param name="forDevice">
    /// Applied to each allowed address after the check (the Android emulator's loopback rewrite).
    /// </param>
    public static (SyncEndpoints Sync, ApiEndpoint Api) FromSettings(
        string? supabaseUrl, string? supabaseApiKey, string? powerSyncUrl, string? apiUrl, Func<Uri, Uri> forDevice)
    {
        ArgumentNullException.ThrowIfNull(forDevice);
        if (Parse(supabaseUrl) is { } supabase && Parse(powerSyncUrl) is { } powerSync && Parse(apiUrl) is { } api)
        {
            return (new SyncEndpoints(forDevice(supabase), supabaseApiKey ?? "", forDevice(powerSync)), new ApiEndpoint(forDevice(api)));
        }

        return (new SyncEndpoints(Unconfigured, "", Unconfigured), new ApiEndpoint(Unconfigured));
    }
}
