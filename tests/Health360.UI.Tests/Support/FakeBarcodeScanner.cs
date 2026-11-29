using Health360.UI.Data;

namespace Health360.UI.Tests.Support;

/// <summary>The camera scanner: hands back <see cref="Next"/>, unavailable unless a test turns it on.</summary>
public sealed class FakeBarcodeScanner : IBarcodeScanner
{
    public bool IsAvailable { get; set; }

    public BarcodeScan Next { get; set; } = BarcodeScan.Cancelled;

    /// <summary>When set, the scan waits until it completes, as while the camera page is open.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public int Scans { get; private set; }

    /// <summary>When set, the scan fails with it, as when the camera can't start.</summary>
    public Exception? Throws { get; set; }

    public async Task<BarcodeScan> ScanAsync()
    {
        Scans++;
        if (Gate is { } gate) await gate.Task.ConfigureAwait(false);
        if (Throws is { } failure) throw failure;
        return Next;
    }
}
