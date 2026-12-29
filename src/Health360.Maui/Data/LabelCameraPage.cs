using BarcodeScanning;
using Health360.UI.Data;
using Microsoft.Extensions.Logging;

namespace Health360.Maui.Data;

/// <summary>
/// The live camera for a nutrition label, shown over the app: the preview with the framing guide drawn on it, Take
/// photo and Cancel. Take photo keeps the next frame (<see cref="CameraView.ForceFrameCapture"/>), turned upright and
/// cropped to what the preview showed (<see cref="LabelFrame"/>). Cancel or Back closes it without one. Nothing is
/// written to disk; the photo goes back to the scan only in memory.
/// </summary>
internal sealed class LabelCameraPage : ContentPage
{
    // How long Take photo waits for a frame before saying it couldn't take one (a camera that stopped delivering).
    private static readonly TimeSpan FrameWait = TimeSpan.FromSeconds(5);

    // The exception's type only: never the frame or anything from it.
    private static readonly Action<ILogger, string, Exception?> EncodeFailed =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "LabelFrameFailed"), "Label camera couldn't turn the frame into a photo: {Error}");

    private const string Tips = "Fit the whole nutrition table, serving size included, inside the frame. Hold the camera straight on, with even light and no glare.";

    private readonly TaskCompletionSource<byte[]?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CameraFacing facing;
    private readonly ILogger logger;
    private readonly CameraView camera;
    private readonly Label hint;
    private readonly Button take;
    private bool closing, waitingForFrame, encoding;

    // Bumped on each Take photo, so a timeout from an earlier attempt doesn't end a later one.
    private int attempt;

    public LabelCameraPage(CameraFacing facing, ILogger logger)
    {
        this.facing = facing;
        this.logger = logger;
        Title = "Photograph a label";
        BackgroundColor = Colors.Black;
        camera = new CameraView
        {
            CameraFacing = facing,
            // 1920 × 1080 frames: enough to read small print, still light enough to preview smoothly.
            CaptureQuality = CaptureQuality.High,
            // The view scans for barcodes on every frame whatever it is asked for; the narrowest set keeps that cheap.
            BarcodeSymbologies = BarcodeFormats.Ean13,
            TapToFocusEnabled = true,
            VibrationOnDetected = false,
        };
        camera.OnImageCaptured += Captured;
        SemanticProperties.SetDescription(camera, "Camera preview");

        // Drawn over the preview, without taking its taps (tap to focus still reaches the camera).
        var guide = new GraphicsView { Drawable = new GuideDrawable(), InputTransparent = true };
        SemanticProperties.SetDescription(guide, "Framing guide: fit the nutrition table inside the frame");

        hint = new Label
        {
            Text = Tips,
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(16, 12),
        };
        take = new Button { Text = "Take photo", AutomationId = "take-label-photo" };
        take.Clicked += (_, _) => Take();
        var cancel = new Button { Text = "Cancel", AutomationId = "cancel-label-photo" };
        cancel.Clicked += (_, _) => _ = CloseAsync(null);

        var buttons = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)],
            ColumnSpacing = 12,
            Margin = new Thickness(16, 0, 16, 16),
        };
        buttons.Add(take, 0, 0);
        buttons.Add(cancel, 1, 0);

        var layout = new Grid { RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)] };
        layout.Add(camera, 0, 0);
        layout.Add(guide, 0, 0);
        layout.Add(hint, 0, 1);
        layout.Add(buttons, 0, 2);
        Content = layout;
    }

    /// <summary>The photo taken, or null when the page closed without one.</summary>
    public Task<byte[]?> Result => result.Task;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        camera.CameraEnabled = true;
    }

    protected override void OnDisappearing()
    {
        // Closed some other way (the window, say): no photo, and a frame already on its way is dropped.
        closing = true;
        camera.ForceFrameCapture = false;
        camera.OnImageCaptured -= Captured;
        camera.CameraEnabled = false;
        result.TrySetResult(null);
        base.OnDisappearing();
    }

    /// <summary>Closes the page without a photo, as Cancel does (the scan was reset or left).</summary>
    public void Cancel() => _ = CloseAsync(null);

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync(null);
        return true;
    }

    private void Take()
    {
        if (closing || waitingForFrame || encoding)
        {
            return;
        }

        waitingForFrame = true;
        take.IsEnabled = false;
        hint.Text = "Hold still…";
        // The next frame the camera delivers comes back through OnImageCaptured; one is enough.
        camera.ForceFrameCapture = true;
        var current = ++attempt;
        Dispatcher.DispatchDelayed(FrameWait, () =>
        {
            if (closing || current != attempt || !waitingForFrame)
            {
                return;
            }

            waitingForFrame = false;
            camera.ForceFrameCapture = false;
            Retry("The camera didn't send a picture. Try again, or cancel and choose a photo.");
        });
    }

    private void Retry(string message)
    {
        take.IsEnabled = true;
        hint.Text = message;
    }

    private async void Captured(object? sender, OnImageCapturedEventArg e)
    {
        // Raised on the main thread; ForceFrameCapture keeps capturing until it is turned off.
        camera.ForceFrameCapture = false;
        var image = e.Image;
        // One frame per tap: any other the camera had already queued is dropped before anything is done with it.
        if (closing || !waitingForFrame)
        {
            image.Dispose();
            return;
        }

        waitingForFrame = false;
        encoding = true;
        byte[]? jpeg = null;
        try
        {
            jpeg = await LabelFrame.EncodeAsync(image, LabelFrame.UprightTurn(facing), camera.Width, camera.Height).ConfigureAwait(true);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            // The member can try again; only the kind of failure is logged.
            EncodeFailed(logger, x.GetType().Name, null);
        }
        finally
        {
            encoding = false;
            image.Dispose();
        }

        if (closing)
        {
            return;
        }

        if (jpeg is null)
        {
            Retry("Couldn't take the photo. Try again, or cancel and choose a photo.");
            return;
        }

        await CloseAsync(jpeg).ConfigureAwait(true);
    }

    private async Task CloseAsync(byte[]? jpeg)
    {
        if (closing)
        {
            return;
        }

        closing = true;
        camera.ForceFrameCapture = false;
        camera.CameraEnabled = false;
        result.TrySetResult(jpeg);
        // Only this page: never another modal that has opened on top or replaced it.
        if (Navigation.ModalStack is [.., var top] && ReferenceEquals(top, this))
        {
            await Navigation.PopModalAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The guide (<see cref="LabelFraming.Guide"/>): the preview dimmed outside it, its edge and its corners marked.
    /// </summary>
    private sealed class GuideDrawable : IDrawable
    {
        private static readonly Color Shade = Color.FromRgba(0, 0, 0, 0.45);

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            var guide = LabelFraming.Guide(dirtyRect.Width, dirtyRect.Height);
            if (guide.Width <= 0 || guide.Height <= 0)
            {
                return;
            }

            float left = (float)guide.X, top = (float)guide.Y, right = (float)guide.Right, bottom = (float)guide.Bottom;
            canvas.FillColor = Shade;
            canvas.FillRectangle(0, 0, dirtyRect.Width, top);
            canvas.FillRectangle(0, bottom, dirtyRect.Width, dirtyRect.Height - bottom);
            canvas.FillRectangle(0, top, left, bottom - top);
            canvas.FillRectangle(right, top, dirtyRect.Width - right, bottom - top);

            canvas.StrokeColor = Colors.White.WithAlpha(0.6f);
            canvas.StrokeSize = 1;
            canvas.DrawRectangle(left, top, right - left, bottom - top);

            var arm = Math.Min(right - left, bottom - top) * 0.12f;
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 4;
            canvas.StrokeLineCap = LineCap.Round;
            Corner(canvas, left, top, arm, arm);
            Corner(canvas, right, top, -arm, arm);
            Corner(canvas, left, bottom, arm, -arm);
            Corner(canvas, right, bottom, -arm, -arm);
        }

        private static void Corner(ICanvas canvas, float x, float y, float dx, float dy)
        {
            canvas.DrawLine(x, y, x + dx, y);
            canvas.DrawLine(x, y, x, y + dy);
        }
    }
}
