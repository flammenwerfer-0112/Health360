using Health360.LocalDb;

namespace Health360.UI.Tests.Support;

/// <summary>The label reader: hands back <see cref="Next"/>, and records each photo it was given.</summary>
public sealed class FakeLabelReader : ILabelReader
{
    public LabelReadResult Next { get; set; } = LabelReadResult.Of(LabelReadStatus.Unavailable);

    public List<byte[]> Photos { get; } = [];

    public Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        Photos.Add(jpeg);
        return Task.FromResult(Next);
    }
}
