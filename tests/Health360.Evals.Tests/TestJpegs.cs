namespace Health360.Evals.Tests;

/// <summary>Minimal JPEGs of any size, optionally with EXIF holding an orientation and GPS text as a phone writes it.</summary>
public static class TestJpegs
{
    public const string GpsText = "GPS 51.5007N 0.1246W";

    public static byte[] Plain(int width = 1, int height = 1, byte seed = 0x12) => Build([], width, height, seed);

    public static byte[] WithGps(int orientation = 1, int width = 1, int height = 1) => Build(Exif(orientation), width, height, 0x12);

    private static byte[] Segment(byte marker, byte[] payload) =>
        [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload];

    private static byte[] Exif(int orientation) =>
        Segment(0xE1, [
            .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0,
            .. System.Text.Encoding.ASCII.GetBytes(GpsText),
        ]);

    private static byte[] Build(byte[] metadata, int width, int height, byte seed) =>
    [
        0xFF, 0xD8, .. metadata,
        .. Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]),
        .. Segment(0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0]),
        .. Segment(0xC4, [0, 1, .. new byte[15], 0]),
        .. Segment(0xDA, [1, 1, 0, 0, 63, 0]),
        seed, 0x34, 0xFF, 0xD9,
    ];
}
