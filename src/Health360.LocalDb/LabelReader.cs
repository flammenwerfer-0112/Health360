using System.Text.Json;
using System.Text.Json.Serialization;
using Health360.Contracts.Ai;
using Health360.Domain.Nutrition;
using Health360.Domain.Photos;

namespace Health360.LocalDb;

/// <summary>How reading a label photo ended.</summary>
public enum LabelReadStatus
{
    /// <summary>The label was read; <see cref="LabelReadResult.Reading"/> and its issues are set.</summary>
    Read,

    /// <summary>The photo was sent, but shows no nutrition label that could be read.</summary>
    NoLabel,

    /// <summary>
    /// The server holds no <c>photo_ai</c> consent for this user. Also the answer while a consent given on this
    /// device is still waiting to sync.
    /// </summary>
    ConsentRequired,

    /// <summary>Not a photo this app can send (not a complete JPEG, not upright, or too large); nothing was sent.</summary>
    UnusablePhoto,

    /// <summary>Claude declined to read it.</summary>
    Refused,

    /// <summary>Not signed in as this device's owner; nothing was sent.</summary>
    SignedOut,

    /// <summary>Offline, timed out, busy, not set up, or an answer the app couldn't use. Worth trying again later.</summary>
    Unavailable,
}

/// <summary>A label read: the values as printed, and which of them the label checks think misread.</summary>
public sealed record LabelReadResult(LabelReadStatus Status, LabelOcrOutput? Reading, IReadOnlyList<LabelIssue> Issues)
{
    public static LabelReadResult Of(LabelReadStatus status) => new(status, null, []);

    // The reading is health data; keep it out of logs and debugger displays.
    public override string ToString() => $"LabelReadResult {{ Status = {Status}, Issues = {Issues.Count} }}";
}

/// <summary>Reads the nutrition label in a photo. Nothing is saved by reading; the user confirms the values first.</summary>
public interface ILabelReader
{
    /// <summary>
    /// Reads <paramref name="jpeg"/>, a photo prepared with <see cref="LabelPhoto.Prepare"/>. Failures are returned,
    /// not thrown, unless the caller cancels.
    /// </summary>
    Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken);
}

/// <summary>The label photo as it may leave the device.</summary>
public static class LabelPhoto
{
    /// <summary>
    /// The photo stripped of every kind of metadata (<see cref="JpegMetadata"/>), or null when it can't be sent:
    /// not a complete JPEG, stored sideways (stripping would drop the tag that turns it upright; the capture turns
    /// photos upright, so this is a picked file the app didn't make), or over the API's size limit.
    /// </summary>
    public static byte[]? Prepare(byte[]? jpeg)
    {
        if (jpeg is null || !JpegMetadata.TryStrip(jpeg, out var stripped) || !stripped!.IsUpright)
        {
            return null;
        }

        return Base64Length(stripped.Jpeg.Length) <= LabelOcrRequestValidator.MaxImageBase64Chars ? stripped.Jpeg : null;
    }

    private static long Base64Length(long bytes) => (bytes + 2) / 3 * 4;
}

/// <summary>
/// Reads label photos through <c>POST ai/label-ocr</c> (<c>Health360.Server</c>'s <c>AiEndpoints</c>), which sends
/// them to Claude only with the user's <c>photo_ai</c> consent. Only a photo that is already stripped of its
/// metadata is sent; the server refuses anything else too.
/// </summary>
public sealed class ApiLabelReader(ApiClient api) : ILabelReader
{
    // As ASP.NET Core writes it (camelCase, enums as numbers), read strictly: a field missing, null where the record
    // doesn't allow it, or a number sent as text fails the answer rather than defaulting. A field the app doesn't know
    // is ignored, so a newer server can add one.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) },
    };

    private static readonly LabelOcrOutputValidator Validator = new();

    private readonly ApiClient api = api ?? throw new ArgumentNullException(nameof(api));

    public async Task<LabelReadResult> ReadAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        // Checked here as well as by the caller: nothing that still carries metadata leaves through this path.
        if (!JpegMetadata.IsStripped(jpeg) || LabelPhoto.Prepare(jpeg) is null)
        {
            return LabelReadResult.Of(LabelReadStatus.UnusablePhoto);
        }

        var body = JsonSerializer.Serialize(new LabelOcrRequest(Convert.ToBase64String(jpeg)), Json);
        var response = await api.PostJsonAsync("ai/label-ocr", body, cancellationToken).ConfigureAwait(false);
        return response.Status switch
        {
            ApiStatus.Ok => Parse(response.Body),
            ApiStatus.Forbidden => LabelReadResult.Of(LabelReadStatus.ConsentRequired),
            ApiStatus.SignedOut => LabelReadResult.Of(LabelReadStatus.SignedOut),
            ApiStatus.Failed when response.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity =>
                LabelReadResult.Of(LabelReadStatus.Refused),
            ApiStatus.Failed when response.StatusCode == System.Net.HttpStatusCode.BadRequest =>
                LabelReadResult.Of(LabelReadStatus.UnusablePhoto),
            _ => LabelReadResult.Of(LabelReadStatus.Unavailable),
        };
    }

    /// <summary>
    /// The reading in an API answer, checked as the server checks Claude's output; anything else (not JSON, a
    /// field missing, values the validator refuses, an unknown issue) is <see cref="LabelReadStatus.Unavailable"/>.
    /// </summary>
    public static LabelReadResult Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return LabelReadResult.Of(LabelReadStatus.Unavailable);
        }

        LabelOcrResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<LabelOcrResponse>(body, Json);
        }
        catch (JsonException)
        {
            return LabelReadResult.Of(LabelReadStatus.Unavailable);
        }

        if (response?.Reading is not { } reading || response.Issues is null || !Validator.Validate(reading).IsValid
            || !response.Issues.All(Known))
        {
            return LabelReadResult.Of(LabelReadStatus.Unavailable);
        }

        return reading.Readable
            ? new LabelReadResult(LabelReadStatus.Read, reading, response.Issues)
            : LabelReadResult.Of(LabelReadStatus.NoLabel);
    }

    private static bool Known(LabelIssue? issue) =>
        issue is not null && Enum.IsDefined(issue.Kind) && (issue.Column is null || Enum.IsDefined(issue.Column.Value))
        && issue.Fields is not null && issue.Fields.All(Enum.IsDefined);

    public override string ToString() => nameof(ApiLabelReader);
}
