using System.Net;
using System.Text.Json;

namespace Lembos.Identity.Client;

/// <summary>
/// What the token endpoint answered: a token, or the OAuth error saying why not.
/// </summary>
/// <remarks>
/// A refusal is an answer, not an exception. The Portal treats one as the end of a session, a pipeline turns it
/// into the failure its job reports, and a test asserts it. Only <see cref="ServiceAccountTokenSource"/> throws.
/// </remarks>
public sealed class TokenResponse
{
    private TokenResponse(HttpStatusCode status, string body, TimeSpan? retryAfter)
    {
        Status = status;
        Body = body;
        RetryAfter = retryAfter;

        var document = Parse(body);

        AccessToken = Read(document, "access_token");
        RefreshToken = Read(document, "refresh_token");
        Error = Read(document, "error");
        ErrorDescription = Read(document, "error_description");

        ExpiresIn = document is { } root
                    && root.TryGetProperty("expires_in", out var expires)
                    && expires.ValueKind is JsonValueKind.Number
                    && expires.TryGetInt32(out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }

    public HttpStatusCode Status { get; }

    public string? AccessToken { get; }

    /// <summary>Issued only to a signed-in session; a machine asks again with its own credential instead.</summary>
    public string? RefreshToken { get; }

    /// <summary>How long the access token lasts from when it was issued, when the server gave a lifetime.</summary>
    public TimeSpan? ExpiresIn { get; }

    public string? Error { get; }

    public string? ErrorDescription { get; }

    /// <summary>
    /// When a refusal for too many requests says to try again. Identity limits requests per client and per address.
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The body as the server sent it, for a caller that needs something this class does not read.</summary>
    public string Body { get; }

    public bool Issued => (int)Status is >= 200 and < 300 && AccessToken is { Length: > 0 };

    /// <summary>
    /// Why no token was issued, in one line: the OAuth error and its description.
    /// </summary>
    /// <remarks>
    /// The error tells "this key is not the account's" apart from "no such client" and from "the account requires
    /// delegation". The status is the same for all three.
    /// </remarks>
    public string Describe() => (Error, ErrorDescription) switch
    {
        _ when Issued => "a token was issued",
        ({ } error, { } description) => $"{error} — {description}",
        ({ } error, null) => error,
        _ when (int)Status is >= 200 and < 300 => "the answer carried no access_token",
        _ => string.IsNullOrWhiteSpace(Body) ? "no detail given" : Body
    };

    internal static async Task<TokenResponse> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        new(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(cancellationToken),
            response.Headers.RetryAfter?.Delta);

    // A proxy's error page or an empty 502 is not JSON, and the refusal should still say what came back.
    private static JsonElement? Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Read(JsonElement? document, string property) =>
        document is { } root && root.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;
}
