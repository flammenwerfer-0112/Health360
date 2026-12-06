using System.Buffers.Binary;
using System.Security.Cryptography;
using Health360.Contracts.Ai;
using Health360.Domain.Photos;

namespace Health360.Evals.LabelOcr;

/// <summary>
/// Eval photos as the app would send them: upright, no side longer than the app's capture size, and stripped of every
/// kind of metadata by the same code the device uses (<see cref="JpegMetadata"/>).
/// </summary>
public static class EvalPhotos
{
    /// <summary>
    /// The longest side the app's capture produces (<c>IPhotoCapture.PhotoMaxSide</c> in Health360.UI), so the eval
    /// scores photos of the size real scans have.
    /// </summary>
    public const int MaxSide = 2048;

    /// <summary>The command that turns phone photos into ones <see cref="Prepare"/> accepts (ImageMagick 7).</summary>
    public const string ResizeCommand = "magick mogrify -auto-orient -resize \"2048x2048>\" -quality 85 *.jpg";

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The photo stripped of its metadata, or null with the reason it can't be used.</summary>
    public static byte[]? Prepare(byte[] original, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!JpegMetadata.TryStrip(original, out var stripped))
        {
            problem = "not a complete JPEG (photos must be JPEG; set the camera to JPEG rather than HEIF).";
            return null;
        }

        if (!stripped!.IsUpright)
        {
            problem = $"stored sideways (EXIF orientation {stripped.Orientation}), and stripping drops the tag that turns it upright. " +
                $"Turn it upright first: {ResizeCommand}";
            return null;
        }

        problem = Problem(stripped.Jpeg, requireStripped: false);
        return problem is null ? stripped.Jpeg : null;
    }

    /// <summary>Why the photo can't be used as it is, or null.</summary>
    public static string? Problem(byte[] jpeg, bool requireStripped)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (requireStripped && !JpegMetadata.IsStripped(jpeg))
        {
            return "still carries metadata (EXIF, location, comments). Add it with the 'add' command, which strips it.";
        }

        if (Size(jpeg) is not { } size)
        {
            return "no image size could be read.";
        }

        if (Math.Max(size.Width, size.Height) > MaxSide)
        {
            return $"{size.Width}×{size.Height} is larger than the app sends (longest side {MaxSide}). Resize it first: {ResizeCommand}";
        }

        return (jpeg.Length + 2L) / 3 * 4 > LabelOcrRequestValidator.MaxImageBase64Chars
            ? "too large for the API's image limit."
            : null;
    }

    /// <summary>The width and height in the frame header, or null when there is none.</summary>
    public static (int Width, int Height)? Size(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        var i = 2;
        while (i + 4 <= jpeg.Length)
        {
            if (jpeg[i] != 0xFF)
            {
                return null;
            }

            while (i < jpeg.Length && jpeg[i] == 0xFF)
            {
                i++;
            }

            if (i + 3 > jpeg.Length)
            {
                return null;
            }

            var marker = jpeg[i++];
            if (marker is 0xD9 or 0xDA)
            {
                return null;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[i..]);
            if (length < 2 || i + length > jpeg.Length)
            {
                return null;
            }

            // Start of frame: any SOFn but DHT (C4), JPG (C8) and DAC (CC). Precision, then height, then width.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return length < 7
                    ? null
                    : (BinaryPrimitives.ReadUInt16BigEndian(jpeg[(i + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(jpeg[(i + 3)..]));
            }

            i += length;
        }

        return null;
    }
}
