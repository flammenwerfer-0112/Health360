using BarcodeScanning;
using Health360.UI.Data;

namespace Health360.Maui.Data;

/// <summary>
/// The live camera, shown over the app while scanning. It reads EAN-13, EAN-8, UPC-A and UPC-E only, in the visible
/// preview, and closes on the first code that passes its check digit. Cancel or Back closes it without one.
/// </summary>
internal sealed class BarcodeScanPage : ContentPage
{
    private const BarcodeFormats Retail = BarcodeFormats.Ean13 | BarcodeFormats.Ean8 | BarcodeFormats.Upca | BarcodeFormats.Upce;

    private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CameraView camera;
    private bool closing;

    public BarcodeScanPage(CameraFacing facing)
    {
        Title = "Scan a barcode";
        BackgroundColor = Colors.Black;
        camera = new CameraView
        {
            BarcodeSymbologies = Retail,
            CameraFacing = facing,
            // Only what is in the preview, so a code at the edge of the sensor isn't read unseen.
            ViewfinderMode = true,
            TapToFocusEnabled = true,
            VibrationOnDetected = false,
        };
        camera.OnDetectionFinished += Detected;
        SemanticProperties.SetDescription(camera, "Camera preview");

        var hint = new Label
        {
            Text = "Point the camera at the barcode. It is read as soon as it is in view. If the picture stays dark, another app may be using the camera: cancel and type the code.",
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(16, 12),
        };
        var cancel = new Button { Text = "Cancel", AutomationId = "cancel-scan", Margin = new Thickness(16, 0, 16, 16) };
        cancel.Clicked += (_, _) => _ = CloseAsync(null);

        var layout = new Grid { RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)] };
        layout.Add(camera, 0, 0);
        layout.Add(hint, 0, 1);
        layout.Add(cancel, 0, 2);
        Content = layout;
    }

    /// <summary>The code read, or null when the page closed without one.</summary>
    public Task<string?> Result => result.Task;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        camera.CameraEnabled = true;
    }

    protected override void OnDisappearing()
    {
        // Closed some other way (the window, say): the scan ends without a code, and a detection already queued is
        // dropped rather than closing whatever is on screen now.
        closing = true;
        camera.OnDetectionFinished -= Detected;
        camera.CameraEnabled = false;
        result.TrySetResult(null);
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync(null);
        return true;
    }

    private void Detected(object? sender, OnDetectionFinishedEventArg e)
    {
        if (closing)
        {
            return;
        }

        foreach (var barcode in e.BarcodeResults)
        {
            var value = string.IsNullOrEmpty(barcode.RawValue) ? barcode.DisplayValue : barcode.RawValue;
            if (ScannedCode.FromRetail(value, barcode.BarcodeFormat == BarcodeFormats.Upce) is { } code)
            {
                _ = MainThread.InvokeOnMainThreadAsync(() => CloseAsync(code));
                return;
            }
        }
    }

    private async Task CloseAsync(string? code)
    {
        if (closing)
        {
            return;
        }

        closing = true;
        camera.CameraEnabled = false;
        result.TrySetResult(code);
        // Only this page: never another modal that has opened on top or replaced it.
        if (Navigation.ModalStack is [.., var top] && ReferenceEquals(top, this))
        {
            await Navigation.PopModalAsync().ConfigureAwait(true);
        }
    }
}
