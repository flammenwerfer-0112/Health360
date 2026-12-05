using Health360.LocalDb;
using PowerSync.Common.Client;

namespace Health360.UI.Data;

/// <summary>
/// Reading a nutrition label from a photo (docs/FEATURES.md, Nutrition-label OCR), and the <c>photo_ai</c> consent it
/// needs. The photo goes to the server, and from there to Claude, only while the signed-in profile's latest decision
/// on this device is a grant; the server checks its own copy of the consent again.
/// </summary>
public sealed class LabelScanService(PowerSyncDatabase db, ProfileService profiles, ILabelReader reader, TimeProvider clock)
{
    /// <summary>
    /// The version of the <c>photo_ai</c> wording a decision is recorded against. Change it when what the consent
    /// screen says changes, so the history shows which wording each decision was made on.
    /// </summary>
    public const string PhotoAiVersion = "2026-12-05";

    /// <summary>False where the app can't reach a label reader (a host without the API).</summary>
    public bool IsAvailable => reader is not NoLabelReader;

    /// <summary>Whether the signed-in profile's latest <c>photo_ai</c> decision on this device is a grant.</summary>
    public async Task<bool> HasPhotoAiAsync()
    {
        if (profiles.Profile?.Id is not { } profileId)
        {
            return false;
        }

        return (await Consents.LatestAsync(db, profileId, Consents.PhotoAi).ConfigureAwait(false))?.Granted == 1;
    }

    /// <summary>
    /// Records a grant or a withdrawal of <c>photo_ai</c>, saved on this device and synced like any change. Until it
    /// reaches the server, the server still acts on the previous decision.
    /// </summary>
    public Task SetPhotoAiAsync(bool granted)
    {
        var profileId = profiles.Profile?.Id ?? throw new InvalidOperationException("No profile is signed in.");
        return Consents.RecordAsync(db, profileId, Consents.PhotoAi, PhotoAiVersion, granted, clock);
    }

    /// <summary>
    /// Reads the label in <paramref name="jpeg"/> (prepared with <see cref="LabelPhoto.Prepare"/>). Without a grant
    /// on this device nothing is sent: the answer is <see cref="LabelReadStatus.ConsentRequired"/>.
    /// </summary>
    public async Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken = default)
    {
        // The grant must be the signed-in profile's when the photo goes: one that changed during the check isn't.
        if (profiles.Profile?.Id is not { } profileId
            || (await Consents.LatestAsync(db, profileId, Consents.PhotoAi).ConfigureAwait(false))?.Granted != 1
            || profiles.Profile?.Id != profileId)
        {
            return LabelReadResult.Of(LabelReadStatus.ConsentRequired);
        }

        return await reader.ReadAsync(jpeg, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>What the <c>photo_ai</c> consent says, wherever it is asked or shown.</summary>
public static class PhotoAiText
{
    public const string What =
        "To read a nutrition label, Health360 sends the photo to its server and on to Anthropic, whose Claude AI reads " +
        "the values. Only the photo is sent, with its location and camera details removed first. Health360 doesn't " +
        "keep it, and nothing is saved until you've checked every value.";

    public const string Withdraw = "You can withdraw this at any time in Settings.";
}

/// <summary>For hosts without the API (and tests that don't need one): reading a label is never available.</summary>
public sealed class NoLabelReader : ILabelReader
{
    public Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken) =>
        Task.FromResult(LabelReadResult.Of(LabelReadStatus.Unavailable));
}
