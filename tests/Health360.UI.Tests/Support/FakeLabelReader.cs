using Health360.LocalDb;

namespace Health360.UI.Tests.Support;

/// <summary>The label reader: hands back <see cref="Next"/>, and records each photo it was given.</summary>
public sealed class FakeLabelReader : ILabelReader
{
    public LabelReadResult Next { get; set; } = LabelReadResult.Of(LabelReadStatus.Unavailable);

    public List<byte[]> Photos { get; } = [];

    /// <summary>When set, a read waits for it (or for its cancellation) before answering.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>The token the last read was given.</summary>
    public CancellationToken LastToken { get; private set; }

    public async Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        Photos.Add(jpeg);
        LastToken = cancellationToken;
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Next;
    }
}
