using Health360.UI.Data;

namespace Health360.UI.Tests.Support;

/// <summary>The in-app label camera: off unless <see cref="IsAvailable"/> is set; hands back <see cref="Next"/>.</summary>
public sealed class FakeLabelCamera : ILabelCamera
{
    public bool IsAvailable { get; set; }

    public LabelShot Next { get; set; } = LabelShot.Taken(Jpegs.WithGps());

    public int Shots { get; private set; }

    /// <summary>When set, the camera stays "open" until it completes or the scan cancels it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>The token of the last shot, to see whether the scan closed the camera.</summary>
    public CancellationToken LastToken { get; private set; }

    public async Task<LabelShot> TakeAsync(CancellationToken cancellationToken)
    {
        Shots++;
        LastToken = cancellationToken;
        if (Gate is { } gate)
        {
            try
            {
                await gate.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return LabelShot.Cancelled;
            }
        }

        return Next;
    }
}
