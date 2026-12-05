namespace Health360.Server.Tests.Support;

/// <summary>
/// A minimal JPEG, optionally with EXIF holding an orientation and GPS text as a phone's camera writes it. The server
/// strips it again before it reaches Claude, so none of the EXIF may appear in a request.
/// </summary>
public static class Jpegs
{
    /// <summary>The GPS text inside an EXIF segment, to check a request for.</summary>
    public const string GpsText = "GPS 51.5007N 0.1246W";

    public static byte[] Plain() => Build([]);

    public static byte[] WithGps(int orientation = 1) => Build(Exif(orientation));

    /// <summary>EXIF whose TIFF header is cut short, so no orientation can be read from it.</summary>
    public static byte[] WithBrokenExif() => Build(Segment(0xE1, [.. "Exif\0\0II"u8, 42]));

    private static byte[] Segment(byte marker, byte[] payload) =>
        [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload];

    // Little-endian TIFF, one IFD0 entry (the orientation), then the GPS text.
    private static byte[] Exif(int orientation) =>
        Segment(0xE1, [
            .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0,
            .. System.Text.Encoding.ASCII.GetBytes(GpsText),
        ]);

    private static byte[] Build(byte[] metadata) =>
    [
        0xFF, 0xD8, .. metadata,
        .. Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]),
        .. Segment(0xC0, [8, 0, 1, 0, 1, 1, 1, 0x11, 0]),
        .. Segment(0xC4, [0, 1, .. new byte[15], 0]),
        .. Segment(0xDA, [1, 1, 0, 0, 63, 0]),
        0x12, 0x34, 0xFF, 0xD9,
    ];
}
