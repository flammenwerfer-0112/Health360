using BarcodeScanning;
using Health360.UI.Data;
#if ANDROID
using Android.Content.PM;
#elif WINDOWS
using Windows.Devices.Enumeration;
using Windows.Security.Authorization.AppCapabilityAccess;
#endif

namespace Health360.Maui.Data;

/// <summary>
/// The camera barcode scanner: a live camera page (<see cref="BarcodeScanPage"/>) over the app, closed as soon as it
/// reads a retail barcode. Detection runs on the device (ML Kit on Android, zxing-cpp on Windows, through
/// BarcodeScanning.Native.Maui); no frame is saved or sent anywhere.
/// </summary>
public sealed class MauiBarcodeScanner : IBarcodeScanner
{
    // Whether a camera is there is asked on each scan, so a webcam plugged in later is found.
    public bool IsAvailable => true;

    public Task<BarcodeScan> ScanAsync() => MainThread.InvokeOnMainThreadAsync(ScanOnMainThreadAsync);

    private static async Task<BarcodeScan> ScanOnMainThreadAsync()
    {
        if (await CameraAsync().ConfigureAwait(true) is not { } facing)
        {
            return BarcodeScan.NoCamera;
        }

        if (!await MayUseCameraAsync().ConfigureAwait(true))
        {
            return BarcodeScan.NoPermission;
        }

        if (Application.Current?.Windows is not [{ Page.Navigation: { } navigation }, ..])
        {
            return BarcodeScan.Cancelled;
        }

        var page = new BarcodeScanPage(facing);
        await navigation.PushModalAsync(page).ConfigureAwait(true);
        return await page.Result.ConfigureAwait(true) is { } code ? BarcodeScan.Scanned(code) : BarcodeScan.Cancelled;
    }

    /// <summary>
    /// The camera to scan with, or null when there is none: the rear camera where there is one, else the front one
    /// (some tablets have only that), since the scanner page opens the rear camera unless told otherwise.
    /// </summary>
    private static async Task<CameraFacing?> CameraAsync()
    {
#if ANDROID
        await Task.CompletedTask.ConfigureAwait(true);
        var packages = Platform.AppContext.PackageManager;
        if (packages?.HasSystemFeature(PackageManager.FeatureCamera) == true)
        {
            return CameraFacing.Back;
        }

        if (packages?.HasSystemFeature(PackageManager.FeatureCameraFront) == true)
        {
            return CameraFacing.Front;
        }

        // An external camera only: the scanner's default selection.
        return packages?.HasSystemFeature(PackageManager.FeatureCameraAny) == true ? CameraFacing.Back : null;
#elif WINDOWS
        return (await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)).Count > 0 ? CameraFacing.Back : null;
#else
        await Task.CompletedTask.ConfigureAwait(true);
        return null;
#endif
    }

    /// <summary>
    /// Android asks for the camera permission. Windows has no prompt for an unpackaged app, but its camera privacy
    /// setting can block it; the scanner library then fails to start the camera without saying so, leaving a dark
    /// preview, so the setting is checked first (Windows 10 2004 and later, where the check exists).
    /// </summary>
    private static async Task<bool> MayUseCameraAsync()
    {
#if ANDROID
        return await Permissions.RequestAsync<Permissions.Camera>().ConfigureAwait(true) == PermissionStatus.Granted;
#elif WINDOWS
        await Task.CompletedTask.ConfigureAwait(true);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return true;
        }

        return AppCapability.Create("webcam").CheckAccess() is not (AppCapabilityAccessStatus.DeniedByUser or AppCapabilityAccessStatus.DeniedBySystem);
#else
        await Task.CompletedTask.ConfigureAwait(true);
        return false;
#endif
    }
}
