using Health360.Domain.Nutrition;

namespace Health360.UI.Data;

/// <summary>How a camera scan ended.</summary>
public enum BarcodeScanStatus
{
    /// <summary>A retail barcode was read (<see cref="BarcodeScan.Code"/>).</summary>
    Scanned,

    /// <summary>The member closed the scanner without a code.</summary>
    Cancelled,

    /// <summary>Camera access was refused; the member can allow it in the system settings.</summary>
    NoPermission,

    /// <summary>This device has no camera the scanner can use.</summary>
    NoCamera,
}

/// <summary>A scan's outcome; <see cref="Code"/> is set only when <see cref="Status"/> is <see cref="BarcodeScanStatus.Scanned"/>.</summary>
public sealed record BarcodeScan(BarcodeScanStatus Status, string? Code)
{
    public static BarcodeScan Scanned(string code) => new(BarcodeScanStatus.Scanned, code ?? throw new ArgumentNullException(nameof(code)));

    public static BarcodeScan Cancelled { get; } = new(BarcodeScanStatus.Cancelled, null);

    public static BarcodeScan NoPermission { get; } = new(BarcodeScanStatus.NoPermission, null);

    public static BarcodeScan NoCamera { get; } = new(BarcodeScanStatus.NoCamera, null);
}

/// <summary>
/// The camera barcode scanner. The MAUI app supplies the platform implementation (a live camera page); the shared
/// screens only see this. The code it returns is the digits of an EAN-13, EAN-8 or UPC-A, a UPC-E already expanded to
/// its UPC-A, so the lookup chain checks it like a typed one. No camera frame is kept.
/// </summary>
public interface IBarcodeScanner
{
    /// <summary>False where the app can't scan at all; the screen then offers only typing the code.</summary>
    bool IsAvailable { get; }

    Task<BarcodeScan> ScanAsync();
}

/// <summary>What a scanner read, as the code the lookup chain takes.</summary>
public static class ScannedCode
{
    /// <summary>
    /// The code for a retail barcode the scanner read, or null when it isn't one (a misread, or another symbology).
    /// A UPC-E is expanded to its UPC-A (<see cref="Gtin.ExpandUpcE"/>); a scanner that already expanded it is taken
    /// as it is. Anything else must pass <see cref="Gtin.Normalize"/>, which checks the check digit.
    /// </summary>
    public static string? FromRetail(string? value, bool isUpcE)
    {
        var digits = value?.Trim();
        if (string.IsNullOrEmpty(digits))
        {
            return null;
        }

        // An 8-digit UPC-E that fails its check is a misread, never retried as the EAN-8 with the same digits.
        if (isUpcE && digits.Length == 8)
        {
            return Gtin.ExpandUpcE(digits);
        }

        return Gtin.Normalize(digits) is null ? null : digits;
    }
}

/// <summary>For hosts without a scanner (and tests that don't need one).</summary>
public sealed class NoBarcodeScanner : IBarcodeScanner
{
    public bool IsAvailable => false;

    public Task<BarcodeScan> ScanAsync() => Task.FromResult(BarcodeScan.NoCamera);
}
