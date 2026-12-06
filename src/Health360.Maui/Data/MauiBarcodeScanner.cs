using Health360.UI.Data;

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
        if (await DeviceCamera.FacingAsync().ConfigureAwait(true) is not { } facing)
        {
            return BarcodeScan.NoCamera;
        }

        if (!await DeviceCamera.MayUseAsync().ConfigureAwait(true))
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
}
