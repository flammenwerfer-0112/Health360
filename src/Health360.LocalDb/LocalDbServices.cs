using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PowerSync.Common.Client;

namespace Health360.LocalDb;

public static class LocalDbServices
{
    /// <summary>How long one photo file upload may take before it is abandoned and retried later.</summary>
    public static readonly TimeSpan PhotoUploadTimeout = TimeSpan.FromMinutes(5);

    /// <summary>How long a catalogue search may take before the Food tab treats the catalogue as offline.</summary>
    public static readonly TimeSpan CatalogueSearchTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long one API request may take. Above the server's own 10 s upstream timeout, because a USDA barcode
    /// lookup can make several upstream requests; a step that runs out is reported as unreached.
    /// </summary>
    public static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long reading a label photo may take: Claude reads the image, and a reading the server's checks refuse is
    /// sent back once for repair, so it can take two model calls.
    /// </summary>
    public static readonly TimeSpan AiRequestTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Registers the PowerSync database, the PostgREST writer, the connector and <see cref="LocalDatabase"/>.
    /// The host registers what is platform- or session-specific: <see cref="SyncEndpoints"/>,
    /// <see cref="ISupabaseSession"/>, <see cref="IDatabaseOwnerStore"/> and logging.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="source">The SQLite file to open, through the platform's open factory.</param>
    /// <param name="photoDirectory">
    /// A directory in the app's private storage for progress photos waiting to upload. When given, the
    /// <see cref="PhotoUploader"/> is registered too.
    /// </param>
    public static IServiceCollection AddLocalDatabase(
        this IServiceCollection services,
        Func<IServiceProvider, IDatabaseSource> source,
        Func<IServiceProvider, string>? photoDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new PowerSyncDatabase(new PowerSyncDatabaseOptions
        {
            Database = source(provider),
            Schema = AppSchema.Schema,
        }));
        services.AddSingleton<IRemoteWriter>(provider =>
        {
            var endpoints = provider.GetRequiredService<SyncEndpoints>();
            // The platform's default handler (AndroidMessageHandler on Android), so the OS trust store applies.
            var http = new HttpClient { BaseAddress = endpoints.SupabaseUrl };
            return new PostgrestWriter(
                http, provider.GetRequiredService<ISupabaseSession>(), provider.GetRequiredService<IDatabaseOwnerStore>(), endpoints.SupabaseApiKey);
        });
        services.AddSingleton<ICatalogueSearch>(provider =>
        {
            var endpoints = provider.GetRequiredService<SyncEndpoints>();
            // A short timeout: a search that can't answer quickly is treated as offline, and the household's own
            // foods are still shown.
            var http = new HttpClient { BaseAddress = endpoints.SupabaseUrl, Timeout = CatalogueSearchTimeout };
            return new PostgrestCatalogueSearch(
                http, provider.GetRequiredService<ISupabaseSession>(), provider.GetRequiredService<IDatabaseOwnerStore>(), endpoints.SupabaseApiKey);
        });
        // Online steps come from AddApiClient (or the host's own IBarcodeOnlineSource registrations); without any,
        // lookup searches the household's foods only.
        services.AddSingleton(provider => new BarcodeLookup(
            provider.GetRequiredService<PowerSyncDatabase>(), provider.GetServices<IBarcodeOnlineSource>()));
        services.AddSingleton<SupabaseConnector>();
        if (photoDirectory is not null)
        {
            services.AddSingleton<IPhotoFileStore>(provider => new DirectoryPhotoFileStore(photoDirectory(provider)));
            services.AddSingleton<IPhotoStorage>(provider =>
            {
                var endpoints = provider.GetRequiredService<SyncEndpoints>();
                // Generous, because a full-size photo on a slow connection takes a while, but finite so a stalled
                // request can't hold the queue. A timeout is retried.
                var http = new HttpClient { BaseAddress = endpoints.SupabaseUrl, Timeout = PhotoUploadTimeout };
                return new SupabasePhotoStorage(
                    http, provider.GetRequiredService<ISupabaseSession>(), provider.GetRequiredService<IDatabaseOwnerStore>(), endpoints.SupabaseApiKey);
            });
            services.AddSingleton<PhotoUploader>();
            services.AddSingleton<PhotoLibrary>();
        }

        services.AddSingleton(provider => new LocalDatabase(
            provider.GetRequiredService<PowerSyncDatabase>(),
            provider.GetRequiredService<IDatabaseOwnerStore>(),
            provider.GetRequiredService<SupabaseConnector>(),
            provider.GetService<ILogger<LocalDatabase>>(),
            provider.GetService<PhotoUploader>()));
        return services;
    }

    /// <summary>
    /// Registers <see cref="ApiClient"/> for <c>Health360.Server</c> at the host's <see cref="ApiEndpoint"/>, and the
    /// API's barcode steps (Open Food Facts, then USDA branded foods) as <see cref="IBarcodeOnlineSource"/>s, and its
    /// label reading as <see cref="ILabelReader"/>. Needs
    /// what <see cref="AddLocalDatabase"/> needs from the host (<see cref="ISupabaseSession"/>,
    /// <see cref="IDatabaseOwnerStore"/>) plus the <see cref="ApiEndpoint"/>.
    /// </summary>
    public static IServiceCollection AddApiClient(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var endpoint = provider.GetRequiredService<ApiEndpoint>();
            // The platform's default handler (AndroidMessageHandler on Android), so the OS trust store applies.
            var http = new HttpClient { BaseAddress = ApiClient.BaseAddress(endpoint.BaseUrl), Timeout = ApiRequestTimeout };
            return new ApiClient(http, provider.GetRequiredService<ISupabaseSession>(), provider.GetRequiredService<IDatabaseOwnerStore>());
        });
        services.AddSingleton<IBarcodeOnlineSource>(provider => ApiBarcodeSource.OpenFoodFacts(provider.GetRequiredService<ApiClient>()));
        services.AddSingleton<IBarcodeOnlineSource>(provider => ApiBarcodeSource.UsdaBranded(provider.GetRequiredService<ApiClient>()));
        // Its own client, for the longer timeout an AI call needs.
        services.AddSingleton<ILabelReader>(provider =>
        {
            var endpoint = provider.GetRequiredService<ApiEndpoint>();
            var http = new HttpClient { BaseAddress = ApiClient.BaseAddress(endpoint.BaseUrl), Timeout = AiRequestTimeout };
            return new ApiLabelReader(new ApiClient(http, provider.GetRequiredService<ISupabaseSession>(), provider.GetRequiredService<IDatabaseOwnerStore>()));
        });
        return services;
    }
}
