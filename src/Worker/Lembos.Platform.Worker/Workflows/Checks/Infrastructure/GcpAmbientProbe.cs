using System.Text.Json;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Whether Google issues this worker a token as its own identity, as a run would ask for one — and as which account.
/// </summary>
/// <remarks>
/// Asked here because the identity belongs to the worker, so the Orchestrator cannot ask with it. Outside Google Cloud,
/// with no <c>GOOGLE_APPLICATION_CREDENTIALS</c> named, nothing answers, and that is the result.
/// </remarks>
internal static class GcpAmbientProbe
{
    /// <summary>Asked for as well, so tokeninfo can say which account the token is for.</summary>
    private const string EmailScope = "https://www.googleapis.com/auth/userinfo.email";

    public static async Task<ProbeResult> ProbeAsync(HttpClient client, GcpAmbientSession session, CancellationToken ct)
    {
        string token;

        try
        {
            token = await GcpSignIn.AmbientTokenAsync([GcpSignIn.CloudPlatformScope, EmailScope], ct);
        }
        catch (GcpSignInRefused refused)
        {
            return new ProbeResult(refused.Status, refused.Message);
        }

        var account = await AccountAsync(client, session.UniverseDomain, token, ct);

        return new ProbeResult(
            VerificationStatus.Reachable,
            $"Google issued {(account is null ? "this worker's own identity" : $"the service account {account}")} a token for "
            + "Google Cloud.",
            account);
    }

    /// <summary>
    /// The account a token is for, as Google's tokeninfo says; null where it names none. The token goes in the body, so
    /// no log of an address holds it.
    /// </summary>
    private static async Task<string?> AccountAsync(HttpClient client, string universeDomain, string token, CancellationToken ct)
    {
        try
        {
            using var response = await client.PostAsync(
                $"https://oauth2.{universeDomain}/tokeninfo",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["access_token"] = token }),
                ct);

            if (!response.IsSuccessStatusCode)
                return null;

            using var read = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return read.RootElement.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.String
                ? email.GetString()
                : null;
        }
        catch (Exception unanswered) when (unanswered is HttpRequestException or JsonException or TaskCanceledException)
        {
            return null;
        }
    }

}
