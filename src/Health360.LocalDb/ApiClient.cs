using System.Net;
using System.Net.Http.Headers;

namespace Health360.LocalDb;

/// <summary>Where the app reaches <c>Health360.Server</c>. Not a secret.</summary>
/// <param name="BaseUrl">The API's base address, such as <c>http://127.0.0.1:5080</c> for a local run.</param>
public sealed record ApiEndpoint(Uri BaseUrl);

/// <summary>How an API request ended.</summary>
public enum ApiStatus
{
    /// <summary>A 2xx answer; <see cref="ApiResponse.Body"/> holds its text.</summary>
    Ok,

    /// <summary>404: the API answered and has nothing at that address.</summary>
    NotFound,

    /// <summary>
    /// Not signed in as the local database's owner, so nothing was sent: either nobody is signed in, or someone else
    /// is and the database hasn't been rebound to them yet.
    /// </summary>
    SignedOut,

    /// <summary>
    /// 403: the API knows who is asking and won't do this for them, such as reading a photo without their
    /// <c>photo_ai</c> consent. Not worth retrying until something changes.
    /// </summary>
    Forbidden,

    /// <summary>
    /// 401: the API refused the token. Reported, not acted on: the session decides when the user is signed out, and
    /// a refusal here (a clock skew, say, or an API configured for another project) must not sign them out.
    /// </summary>
    Unauthorized,

    /// <summary>
    /// Anything else: offline, timed out, 429, 5xx (including 503 while Auth is unreachable) or another 4xx.
    /// <see cref="ApiResponse.StatusCode"/> is set when the API answered at all. Worth retrying later.
    /// </summary>
    Failed,
}

/// <summary>An API answer. <see cref="Body"/> is set only for <see cref="ApiStatus.Ok"/>; never log it.</summary>
public sealed record ApiResponse(ApiStatus Status, HttpStatusCode? StatusCode, string? Body)
{
    public static ApiResponse Of(ApiStatus status, HttpStatusCode? statusCode = null) => new(status, statusCode, null);

    // Keeps the body (health data, or a barcode's product) out of logs and debugger displays.
    public override string ToString() => $"ApiResponse {{ Status = {Status}, StatusCode = {StatusCode} }}";
}

/// <summary>
/// Calls <c>Health360.Server</c> as the signed-in user. The request carries the access token only when it belongs to
/// the local database's owner (as sync and uploads do), so a newly signed-in user's token is never used while the
/// database still holds the previous user's data. Failures are returned, not thrown, unless the caller cancels.
/// </summary>
/// <param name="http">
/// A client whose base address is the API's (<see cref="ApiEndpoint"/>) and whose timeout bounds every request.
/// </param>
/// <param name="session">The signed-in session whose access token the request carries.</param>
/// <param name="owner">The local database's owner.</param>
public sealed class ApiClient(HttpClient http, ISupabaseSession session, IDatabaseOwnerStore owner)
{
    /// <summary>
    /// GETs <paramref name="path"/>, relative to the API's base address (no leading slash, so an API served under a
    /// path prefix works). Each segment the caller puts in must already be escaped.
    /// </summary>
    public Task<ApiResponse> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, path, null, cancellationToken);

    /// <summary>
    /// POSTs <paramref name="json"/> to <paramref name="path"/>, as <see cref="GetAsync"/> GETs. The body is sent as
    /// given; the caller serializes it.
    /// </summary>
    public Task<ApiResponse> PostJsonAsync(string path, string json, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(json);
        return SendAsync(HttpMethod.Post, path, json, cancellationToken);
    }

    private async Task<ApiResponse> SendAsync(HttpMethod method, string path, string? json, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var token = await OwnerSession.TokenAsync(session, owner, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return ApiResponse.Of(ApiStatus.SignedOut);
        }

        try
        {
            using var request = new HttpRequestMessage(method, new Uri(path.TrimStart('/'), UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (json is not null)
            {
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var code = response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return new ApiResponse(ApiStatus.Ok, code, body);
            }

            return code switch
            {
                HttpStatusCode.NotFound => ApiResponse.Of(ApiStatus.NotFound, code),
                HttpStatusCode.Unauthorized => ApiResponse.Of(ApiStatus.Unauthorized, code),
                HttpStatusCode.Forbidden => ApiResponse.Of(ApiStatus.Forbidden, code),
                _ => ApiResponse.Of(ApiStatus.Failed, code),
            };
        }
        catch (HttpRequestException)
        {
            return ApiResponse.Of(ApiStatus.Failed);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient's timeout.
            return ApiResponse.Of(ApiStatus.Failed);
        }
    }

    /// <summary>
    /// The base address as <see cref="HttpClient"/> needs it to resolve relative paths under it: with a trailing
    /// slash, or <c>https://host/api</c> plus <c>foods/…</c> would drop <c>api</c>.
    /// </summary>
    public static Uri BaseAddress(Uri baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        return baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
    }
}
