using System.Reflection;
using Health360.LocalDb;

namespace Health360.Maui.Data;

/// <summary>
/// Where this build syncs, signs in and calls the API, set at build time (<c>Health360SupabaseUrl</c>,
/// <c>Health360SupabaseApiKey</c>, <c>Health360PowerSyncUrl</c>, <c>Health360ApiUrl</c>; see docs/phase0b.md).
/// None of these are secrets: the key is the publishable (anon) key, never the service-role key. Each address must
/// be HTTPS, or plain HTTP to this machine (<see cref="EndpointPolicy"/>); the build refuses any other, and if one
/// gets through anyway the app treats itself as not connected rather than send tokens in the clear.
/// </summary>
public static class AppEndpoints
{
    private static readonly Lazy<(SyncEndpoints Sync, ApiEndpoint Api)> Settings = new(() => EndpointPolicy.FromSettings(
        Read("Health360.SupabaseUrl"), Read("Health360.SupabaseApiKey"), Read("Health360.PowerSyncUrl"), Read("Health360.ApiUrl"), ForDevice));

    public static SyncEndpoints FromBuild() => Settings.Value.Sync;

    /// <summary>The address of <c>Health360.Server</c>.</summary>
    public static ApiEndpoint ApiFromBuild() => Settings.Value.Api;

    private static string Read(string key) =>
        typeof(AppEndpoints).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.Ordinal))?.Value ?? "";

    /// <summary>
    /// The Android emulator reaches the host computer at 10.0.2.2, not 127.0.0.1, so a local stack's
    /// loopback address is rewritten there. Physical devices and Windows keep the address as built.
    /// </summary>
    private static Uri ForDevice(Uri uri)
    {
        if (DeviceInfo.Platform == DevicePlatform.Android && DeviceInfo.DeviceType == DeviceType.Virtual && uri.IsLoopback)
        {
            return new UriBuilder(uri) { Host = "10.0.2.2" }.Uri;
        }

        return uri;
    }
}
