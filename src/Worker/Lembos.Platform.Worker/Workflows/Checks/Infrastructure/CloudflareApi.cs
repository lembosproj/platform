using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>What a check asks of Cloudflare's API with a token.</summary>
/// <remarks>
/// Every answer is an envelope (<c>success</c>, <c>errors</c>, <c>result</c>), so a refusal is read from Cloudflare's
/// own words, not from the status code alone.
/// </remarks>
internal static class CloudflareApi
{
    public const string ApiUrl = "https://api.cloudflare.com/client/v4";

    /// <summary>
    /// Whether the token reaches <paramref name="accountId"/>: the account read by name, or, for a token that may only
    /// touch zones, the account's zones it may see (ADR018).
    /// </summary>
    /// <remarks>
    /// No call answers this for every token. A token that may neither read the account nor list its zones cannot be
    /// told apart from one for another account, so it is refused, saying what to give it.
    /// </remarks>
    public static async Task<ProbeResult> CheckAccountAsync(
        HttpClient client,
        string accountId,
        string token,
        CancellationToken ct)
    {
        var account = $"{ApiUrl}/accounts/{accountId}";

        try
        {
            var (status, body) = await GetAsync(client, account, token, ct);

            if (status == HttpStatusCode.OK)
            {
                var name = body is { } read && read.TryGetProperty("result", out var result)
                    && result.ValueKind == JsonValueKind.Object
                        ? Text(result, "name")
                        : null;

                return new ProbeResult(
                    VerificationStatus.Reachable,
                    $"Cloudflare let the token into the account {name ?? accountId}.",
                    name);
            }

            if (status == HttpStatusCode.Unauthorized)
            {
                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"Cloudflare refused the token ({(int)status}{Said(body)}). It may be wrong, expired or revoked.");
            }

            var (listed, zones) = await GetAsync(client, $"{ApiUrl}/zones?account.id={accountId}&per_page=5", token, ct);
            var names = listed == HttpStatusCode.OK && zones is { } page
                && page.TryGetProperty("result", out var found) && found.ValueKind == JsonValueKind.Array
                    ? found.EnumerateArray().Select(zone => Text(zone, "name")).OfType<string>().ToList()
                    : [];

            if (names.Count > 0)
            {
                var total = zones is { } counted && counted.TryGetProperty("result_info", out var info)
                    && info.TryGetProperty("total_count", out var count) && count.TryGetInt32(out var all)
                        ? all
                        : names.Count;

                return new ProbeResult(
                    VerificationStatus.Reachable,
                    $"The token reaches {total} zone{(total == 1 ? string.Empty : "s")} of account {accountId}: "
                    + string.Join(", ", names) + (total > names.Count ? ", and more" : string.Empty)
                    + ". It may not read the account itself, which a token for zones alone need not.");
            }

            return new ProbeResult(
                VerificationStatus.Unauthorized,
                $"Cloudflare would not let the token read account {accountId} ({(int)status}{Said(body)}), and it sees no "
                + "zone of it. Give it a permission in that account, or Zone Read on the zones it works on — or name "
                + "the account it was made for.");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"Cloudflare did not answer: {Probes.Innermost(error)}");
        }
    }

    /// <summary>
    /// Whether Cloudflare still accepts the token, asked of <paramref name="owner"/>: the account that owns it, or the
    /// user. Verifying needs no permission, so a refusal is the token's, never a policy that narrows what it may do.
    /// </summary>
    /// <remarks>
    /// Verifying names only the token's id. The token's own name and its owner's (the account's name, or the user's
    /// email) are read after it, where the token may read them. A refusal there changes nothing, and the id is given
    /// instead.
    /// </remarks>
    /// <param name="owner">
    /// The owner's API address, <c>…/accounts/{id}</c> or <c>…/user</c>, as the credential names it.
    /// </param>
    public static async Task<ProbeResult> VerifyTokenAsync(HttpClient client, string owner, string token, CancellationToken ct)
    {
        var byAccount = owner.Contains("/accounts/", StringComparison.Ordinal);

        try
        {
            var (status, body) = await GetAsync(client, $"{owner.TrimEnd('/')}/tokens/verify", token, ct);

            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"Cloudflare refused the token ({(int)status}{Said(body)}). It may be wrong, expired or revoked — "
                    + (byAccount
                        ? "or owned by a user or by another account, which the credential must then say."
                        : "or owned by an account, which the credential must then name."));
            }

            if (status != HttpStatusCode.OK || body is not { } answer
                || !answer.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"Cloudflare answered {(int)status}{Said(body)}, which is not a token's verification.");
            }

            var id = Text(result, "id");
            var state = Text(result, "status");

            if (!string.Equals(state, "active", StringComparison.OrdinalIgnoreCase))
            {
                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"Cloudflare holds the token {id} as {state ?? "not active"}. Make a new one, and rotate the credential to it.");
            }

            DateTimeOffset? expiresAt = Text(result, "expires_on") is { } expires
                && DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, out var at)
                    ? at
                    : null;
            var until = expiresAt is { } end
                ? $", until {end.UtcDateTime.ToString("yyyy-MM-dd HH':'mm", CultureInfo.InvariantCulture)} UTC"
                : ", with no expiry";

            var name = id is null ? null : await ReadAsync(client, $"{owner.TrimEnd('/')}/tokens/{id}", token, "name", ct);
            var ownedBy = await ReadAsync(client, owner.TrimEnd('/'), token, byAccount ? "name" : "email", ct);

            return new ProbeResult(
                VerificationStatus.Reachable,
                $"Cloudflare accepted the token {(name is null ? id : $"'{name}'")} as active{until}"
                + (ownedBy is null ? "." : $", for {(byAccount ? "the account " : string.Empty)}{ownedBy}."),
                (name, ownedBy) switch
                {
                    ({ } both, { } of) => $"{both} ({of})",
                    _ => name ?? ownedBy ?? id
                },
                expiresAt);
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"Cloudflare did not answer: {Probes.Innermost(error)}");
        }
    }

    /// <summary><paramref name="field"/> of what <paramref name="url"/> answers; null if it was not read.</summary>
    private static async Task<string?> ReadAsync(
        HttpClient client,
        string url,
        string token,
        string field,
        CancellationToken ct)
    {
        try
        {
            var (status, body) = await GetAsync(client, url, token, ct);

            return status == HttpStatusCode.OK
                   && body is { } answer
                   && answer.TryGetProperty("result", out var result)
                   && result.ValueKind == JsonValueKind.Object
                   && Text(result, field) is { Length: > 0 } read
                ? read
                : null;
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            // The token was verified already; a name it could not be asked for is only a name.
            return null;
        }
    }

    /// <summary>A GET with the token, and the envelope it answered with, or null where the body was not JSON.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement? Body)> GetAsync(
        HttpClient client,
        string url,
        string token,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("lembos");

        using var response = await client.SendAsync(request, ct);

        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return (response.StatusCode, document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return (response.StatusCode, null);
        }
    }

    /// <summary>Cloudflare's first error, as <c>: 1000 Invalid API Token</c>; nothing where it gave none.</summary>
    private static string Said(JsonElement? body) =>
        body is { } envelope
        && envelope.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
        && errors.GetArrayLength() > 0 && errors[0] is var first
            ? $": {(first.TryGetProperty("code", out var code) ? $"{code} " : string.Empty)}{Text(first, "message")}"
            : string.Empty;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
