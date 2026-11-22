using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

namespace Lembos.Orchestrator.Infrastructure.Notifications;

/// <summary>
/// Slack's Web API as the Orchestrator uses it: who a token is, and whether a channel or person exists.
/// </summary>
/// <remarks>Slack answers a refusal with 200 and <c>"ok": false</c>, so the body's <c>error</c> is read.</remarks>
internal static class SlackApi
{
    public const string HttpClientName = "slack";

    /// <summary>The errors that say the token itself is not accepted, not that it may not ask a question.</summary>
    public static readonly IReadOnlySet<string> Refusals = new HashSet<string>(StringComparer.Ordinal)
    {
        "invalid_auth", "not_authed", "token_revoked", "token_expired", "account_inactive"
    };

    /// <summary>Calls <paramref name="method"/> and returns the whole answer, whether <c>ok</c> or not.</summary>
    public static async Task<JsonElement> CallAsync(
        HttpClient client,
        string token,
        string method,
        IReadOnlyDictionary<string, string> arguments,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{SlackAppIdentity.ApiUrl}/{method}")
        {
            Content = new FormUrlEncodedContent(arguments)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return answer.RootElement.Clone();
    }

    public static bool IsOk(JsonElement answer) =>
        answer.TryGetProperty("ok", out var ok) && ok.ValueKind is JsonValueKind.True;

    public static string? Error(JsonElement answer) =>
        answer.TryGetProperty("error", out var error) ? error.GetString() : null;

    public static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
}
