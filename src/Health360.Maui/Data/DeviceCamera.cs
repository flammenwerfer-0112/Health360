using BarcodeScanning;
#if ANDROID
using Android.Content.PM;
#elif WINDOWS
using Windows.Devices.Enumeration;
using Windows.Security.Authorization.AppCapabilityAccess;
#endif

namespace Health360.Maui.Data;

/// <summary>
/// Which camera the in-app camera pages open, and whether the app may use it: shared by the barcode scanner
/// (<see cref="MauiBarcodeScanner"/>) and the label camera (<see cref="MauiLabelCamera"/>), which both show
/// BarcodeScanning.Native.Maui's <see cref="CameraView"/>.
/// </summary>
internal static class DeviceCamera
{
    /// <summary>
    /// The camera to use, or null when there is none it can open: the rear camera where there is one, else the
    /// front one (some tablets have only that). The scanner library selects only by facing, so a device whose only
    /// camera is an external one counts as having none, rather than opening a back camera that isn't there.
    /// </summary>
    public static async Task<CameraFacing?> FacingAsync()
    {
#if ANDROID
        await Task.CompletedTask.ConfigureAwait(true);
        var packages = Platform.AppContext.PackageManager;
        if (packages?.HasSystemFeature(PackageManager.FeatureCamera) == true)
        {
            return CameraFacing.Back;
        }

        return packages?.HasSystemFeature(PackageManager.FeatureCameraFront) == true ? CameraFacing.Front : null;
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
    public static async Task<bool> MayUseAsync()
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
