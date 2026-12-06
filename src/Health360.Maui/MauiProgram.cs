#if DEBUG
using Microsoft.Extensions.Logging;
#endif
using BarcodeScanning;
using Health360.LocalDb;
using Health360.Maui.Data;
using Health360.UI;
using Health360.UI.Auth;
using Health360.UI.Data;

namespace Health360.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.UseBarcodeScanning();

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton(AppEndpoints.FromBuild());
        builder.Services.AddSingleton(AppEndpoints.ApiFromBuild());
        builder.Services.AddSingleton<ISessionStore, SecureSessionStore>();
        builder.Services.AddSingleton<IPhotoCapture, MauiPhotoCapture>();
        builder.Services.AddSingleton<IBarcodeScanner, MauiBarcodeScanner>();
        builder.Services.AddSingleton<ILabelCamera, MauiLabelCamera>();
        builder.Services.AddSingleton<IRestNotifications, MauiRestNotifications>();
        builder.Services.AddMauiLocalDatabase();
        builder.Services.AddApiClient();
        builder.Services.AddHealth360Ui();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
