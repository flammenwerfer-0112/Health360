using BarcodeScanning;
using Health360.UI.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Graphics.Platform;
#if ANDROID
using Android.Hardware.Camera2;
using Bitmap = Android.Graphics.Bitmap;
using Matrix = Android.Graphics.Matrix;
#elif WINDOWS
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
#endif

namespace Health360.Maui.Data;

/// <summary>
/// The in-app label camera: a live camera page (<see cref="LabelCameraPage"/>) over the app with the framing guide in
/// the viewfinder, which the system camera (MediaPicker) can't draw. It uses the barcode scanner's camera
/// (BarcodeScanning.Native.Maui, ADR 0004 and 0005), so it asks for a camera and its permission the same way.
/// </summary>
public sealed class MauiLabelCamera(ILogger<MauiLabelCamera> logger) : ILabelCamera
{
    private readonly ILogger<MauiLabelCamera> logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // Whether a camera is there is asked on each photo, so a webcam plugged in later is found.
    public bool IsAvailable => true;

    public Task<LabelShot> TakeAsync(CancellationToken cancellationToken) =>
        MainThread.InvokeOnMainThreadAsync(() => TakeOnMainThreadAsync(cancellationToken));

    private async Task<LabelShot> TakeOnMainThreadAsync(CancellationToken cancellationToken)
    {
        if (await DeviceCamera.FacingAsync().ConfigureAwait(true) is not { } facing)
        {
            return LabelShot.NoCamera;
        }

        if (!await DeviceCamera.MayUseAsync().ConfigureAwait(true))
        {
            return LabelShot.NoPermission;
        }

        if (Application.Current?.Windows is not [{ Page.Navigation: { } navigation }, ..])
        {
            return LabelShot.Cancelled;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return LabelShot.Cancelled;
        }

        var page = new LabelCameraPage(facing, logger);
        await navigation.PushModalAsync(page).ConfigureAwait(true);
        // The scan was reset or left while the camera was open (or as it opened): close it, without a photo.
        using var closing = cancellationToken.Register(() => MainThread.BeginInvokeOnMainThread(page.Cancel));
        return await page.Result.ConfigureAwait(true) is { } jpeg ? LabelShot.Taken(jpeg) : LabelShot.Cancelled;
    }
}

/// <summary>
/// Turns a camera frame into the label photo: upright, cropped to what the preview showed (<see cref="LabelFraming"/>),
/// no larger than <see cref="IPhotoCapture.PhotoMaxSide"/>, and encoded as a JPEG without metadata. Nothing is written
/// to disk.
/// </summary>
internal static class LabelFrame
{
    /// <summary>
    /// The clockwise turn that makes this platform's raw frames upright as the preview shows them. Android's camera
    /// frames come in the sensor's orientation; Windows webcams deliver them upright.
    /// </summary>
    public static int UprightTurn(CameraFacing facing)
    {
#if ANDROID
        var front = facing == CameraFacing.Front;
        var display = DeviceDisplay.Current.MainDisplayInfo.Rotation switch
        {
            DisplayRotation.Rotation90 => 90,
            DisplayRotation.Rotation180 => 180,
            DisplayRotation.Rotation270 => 270,
            _ => 0,
        };
        return LabelFraming.UprightTurn(SensorOrientation(front), display, front);
#else
        _ = facing;
        return 0;
#endif
    }

    public static Task<byte[]> EncodeAsync(PlatformImage image, int turn, double viewWidth, double viewHeight)
    {
        ArgumentNullException.ThrowIfNull(image);
#if ANDROID
        return Task.Run(() => EncodeAndroid(image.PlatformRepresentation, turn, viewWidth, viewHeight));
#elif WINDOWS
        _ = turn;
        return EncodeWindowsAsync(image, viewWidth, viewHeight);
#else
        _ = (turn, viewWidth, viewHeight);
        throw new PlatformNotSupportedException();
#endif
    }

#if ANDROID
    /// <summary>
    /// How the first camera facing that way is mounted, in degrees (the frames CameraX's default camera for that facing
    /// delivers). 90 for a rear camera and 270 for a front one, the usual mountings, if the camera can't be asked.
    /// </summary>
    private static int SensorOrientation(bool front)
    {
        var fallback = front ? 270 : 90;
        if (Platform.AppContext.GetSystemService(Android.Content.Context.CameraService) is not CameraManager cameras
            || CameraCharacteristics.LensFacing is not { } lensKey
            || CameraCharacteristics.SensorOrientation is not { } orientationKey)
        {
            return fallback;
        }

        var wanted = (int)(front ? Android.Hardware.Camera2.LensFacing.Front : Android.Hardware.Camera2.LensFacing.Back);
        foreach (var id in cameras.GetCameraIdList())
        {
            var characteristics = cameras.GetCameraCharacteristics(id);
            if (characteristics.Get(lensKey) is Java.Lang.Number lens && lens.IntValue() == wanted)
            {
                return characteristics.Get(orientationKey) is Java.Lang.Number degrees ? degrees.IntValue() : fallback;
            }
        }

        return fallback;
    }

    private static byte[] EncodeAndroid(Bitmap source, int turn, double viewWidth, double viewHeight)
    {
        var upright = source;
        Bitmap? cropped = null;
        try
        {
            if (turn != 0)
            {
                using var rotate = new Matrix();
                rotate.PostRotate(turn);
                upright = Bitmap.CreateBitmap(source, 0, 0, source.Width, source.Height, rotate, true);
            }

            var (x, y, width, height) = LabelFraming.Visible(upright.Width, upright.Height, viewWidth, viewHeight);
            var (outWidth, outHeight) = LabelFraming.Fit(width, height, IPhotoCapture.PhotoMaxSide);
            using var scale = new Matrix();
            scale.PostScale(outWidth / (float)width, outHeight / (float)height);
            cropped = Bitmap.CreateBitmap(upright, x, y, width, height, scale, true);

            using var output = new MemoryStream();
            // Bitmap.Compress writes a bare JPEG: no EXIF, so no location, camera or time.
            if (!cropped.Compress(Bitmap.CompressFormat.Jpeg!, IPhotoCapture.JpegQuality, output))
            {
                throw new InvalidOperationException("The frame couldn't be encoded.");
            }

            return output.ToArray();
        }
        finally
        {
            // The frame itself belongs to the PlatformImage, which the caller disposes.
            if (cropped is not null && !ReferenceEquals(cropped, upright) && !ReferenceEquals(cropped, source))
            {
                cropped.Recycle();
                cropped.Dispose();
            }

            if (!ReferenceEquals(upright, source))
            {
                upright.Recycle();
                upright.Dispose();
            }
        }
    }
#elif WINDOWS
    private static async Task<byte[]> EncodeWindowsAsync(PlatformImage image, double viewWidth, double viewHeight)
    {
        // Lossless in memory first, then cropped, scaled and encoded once with the Windows imaging API.
        using var png = new MemoryStream();
        await image.SaveAsync(png, ImageFormat.Png).ConfigureAwait(false);
        png.Position = 0;
        using var input = png.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input);
        var frameWidth = (int)decoder.PixelWidth;
        var frameHeight = (int)decoder.PixelHeight;

        var (x, y, width, height) = LabelFraming.Visible(frameWidth, frameHeight, viewWidth, viewHeight);
        var (outWidth, outHeight) = LabelFraming.Fit(width, height, IPhotoCapture.PhotoMaxSide);
        // The decoder scales the whole frame first and then crops, so the crop is given in scaled pixels.
        var factor = outWidth / (double)width;
        var scaledWidth = Math.Max(outWidth, (int)Math.Round(frameWidth * factor));
        var scaledHeight = Math.Max(outHeight, (int)Math.Round(frameHeight * factor));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)scaledWidth,
            ScaledHeight = (uint)scaledHeight,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds
            {
                X = (uint)Math.Clamp((int)Math.Round(x * factor), 0, scaledWidth - outWidth),
                Y = (uint)Math.Clamp((int)Math.Round(y * factor), 0, scaledHeight - outHeight),
                Width = (uint)outWidth,
                Height = (uint)outHeight,
            },
        };
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(IPhotoCapture.JpegQuality / 100f, PropertyType.Single),
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)outWidth, (uint)outHeight, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();

        output.Seek(0);
        using var result = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(result).ConfigureAwait(false);
        return result.ToArray();
    }
#endif
}
