using Health360.UI.Data;

namespace Health360.UI.Tests.Support;

/// <summary>The in-app label camera: off unless <see cref="IsAvailable"/> is set; hands back <see cref="Next"/>.</summary>
public sealed class FakeLabelCamera : ILabelCamera
{
    public bool IsAvailable { get; set; }

    public LabelShot Next { get; set; } = LabelShot.Taken(Jpegs.WithGps());

    public int Shots { get; private set; }

    public Task<LabelShot> TakeAsync()
    {
        Shots++;
        return Task.FromResult(Next);
    }
}
