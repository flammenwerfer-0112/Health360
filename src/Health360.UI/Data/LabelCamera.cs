namespace Health360.UI.Data;

/// <summary>How a label photo from the in-app camera ended.</summary>
public enum LabelShotStatus
{
    /// <summary>A photo was taken (<see cref="LabelShot.Jpeg"/>).</summary>
    Taken,

    /// <summary>The member closed the camera without taking one.</summary>
    Cancelled,

    /// <summary>Camera access was refused; the member can allow it in the system settings.</summary>
    NoPermission,

    /// <summary>This device has no camera the app can open.</summary>
    NoCamera,
}

/// <summary>A label photo's outcome; <see cref="Jpeg"/> is set only when <see cref="Status"/> is <see cref="LabelShotStatus.Taken"/>.</summary>
public sealed record LabelShot(LabelShotStatus Status, byte[]? Jpeg)
{
    public static LabelShot Taken(byte[] jpeg) => new(LabelShotStatus.Taken, jpeg ?? throw new ArgumentNullException(nameof(jpeg)));

    public static LabelShot Cancelled { get; } = new(LabelShotStatus.Cancelled, null);

    public static LabelShot NoPermission { get; } = new(LabelShotStatus.NoPermission, null);

    public static LabelShot NoCamera { get; } = new(LabelShotStatus.NoCamera, null);

    // The photo is the member's; keep its bytes out of logs and debugger displays.
    public override string ToString() => $"LabelShot {{ Status = {Status} }}";
}

/// <summary>
/// The in-app camera for nutrition labels: a live preview with the framing guide (<see cref="LabelFraming"/>) drawn
/// over it, which the system camera can't show. The MAUI app supplies it; the shared screens only see this. The JPEG
/// it returns is upright, cropped to what the preview showed and written without metadata; the scan still strips it
/// (<c>LabelPhoto.Prepare</c>) like any other photo. Nothing is kept on disk.
/// </summary>
public interface ILabelCamera
{
    /// <summary>False where the app has no in-app camera; the scan then uses the system camera, if any.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Opens the camera and waits for the member. Cancelling closes it and ends as <see cref="LabelShot.Cancelled"/>,
    /// so a scan that is reset or left doesn't leave the camera open.
    /// </summary>
    Task<LabelShot> TakeAsync(CancellationToken cancellationToken);
}

/// <summary>For hosts without an in-app camera (and tests that don't need one).</summary>
public sealed class NoLabelCamera : ILabelCamera
{
    public bool IsAvailable => false;

    public Task<LabelShot> TakeAsync(CancellationToken cancellationToken) => Task.FromResult(LabelShot.NoCamera);
}

/// <summary>A rectangle in a view's or an image's coordinates.</summary>
public readonly record struct FrameRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>
/// Where the in-app label camera draws its framing guide, and which part of a camera frame the preview shows. Both
/// platforms' previews fill their view and crop the overflow, centred (Android's <c>FillCenter</c>, Windows'
/// <c>UniformToFill</c>), so the frame's visible part follows from the two sizes alone.
/// </summary>
public static class LabelFraming
{
    /// <summary>The guide's inset from each edge of the preview, as a share of its shorter side.</summary>
    public const double GuideInset = 0.08;

    /// <summary>
    /// The guide in a preview of <paramref name="viewWidth"/> × <paramref name="viewHeight"/>: the preview inset on every
    /// side by <see cref="GuideInset"/> of its shorter side, so the label fills most of the photo with a margin around
    /// it. Empty for an empty view.
    /// </summary>
    public static FrameRect Guide(double viewWidth, double viewHeight)
    {
        if (!(viewWidth > 0) || !(viewHeight > 0))
        {
            return default;
        }

        var inset = GuideInset * Math.Min(viewWidth, viewHeight);
        return new FrameRect(inset, inset, viewWidth - (2 * inset), viewHeight - (2 * inset));
    }

    /// <summary>
    /// The part of an upright camera frame of <paramref name="frameWidth"/> × <paramref name="frameHeight"/> pixels that
    /// a preview of <paramref name="viewWidth"/> × <paramref name="viewHeight"/> shows when it fills the view, centred:
    /// whole pixels, inside the frame and at least one pixel each way. The whole frame when either size is unknown.
    /// </summary>
    public static (int X, int Y, int Width, int Height) Visible(int frameWidth, int frameHeight, double viewWidth, double viewHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameHeight);
        if (!(viewWidth > 0) || !(viewHeight > 0) || double.IsInfinity(viewWidth) || double.IsInfinity(viewHeight))
        {
            return (0, 0, frameWidth, frameHeight);
        }

        // The frame is scaled until it covers the view, so the view shows the frame's middle at the view's shape.
        var viewAspect = viewWidth / viewHeight;
        var frameAspect = (double)frameWidth / frameHeight;
        int width, height;
        if (frameAspect > viewAspect)
        {
            height = frameHeight;
            width = Math.Clamp((int)Math.Round(frameHeight * viewAspect), 1, frameWidth);
        }
        else
        {
            width = frameWidth;
            height = Math.Clamp((int)Math.Round(frameWidth / viewAspect), 1, frameHeight);
        }

        return ((frameWidth - width) / 2, (frameHeight - height) / 2, width, height);
    }

    /// <summary>
    /// The size to encode a crop of <paramref name="width"/> × <paramref name="height"/> at: unchanged when its longer
    /// side is within <paramref name="maxSide"/>, otherwise scaled down to it, keeping the shape.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int maxSide)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        var longer = Math.Max(width, height);
        if (longer <= maxSide)
        {
            return (width, height);
        }

        var scale = (double)maxSide / longer;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// The clockwise turn, in degrees, that makes a raw frame from an Android camera upright as the preview shows it:
    /// the sensor's mounting (<paramref name="sensorOrientation"/>) less the display's rotation for a rear camera, plus
    /// it for a front one (whose preview is mirrored, but whose raw frame isn't, so the text reads correctly).
    /// </summary>
    public static int UprightTurn(int sensorOrientation, int displayRotation, bool frontFacing)
    {
        var turn = frontFacing ? sensorOrientation + displayRotation : sensorOrientation - displayRotation;
        return ((turn % 360) + 360) % 360;
    }
}
