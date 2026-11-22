using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Lembos.Core;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// How a step signs in to Google: with the token that the Orchestrator minted for it, or as the worker's own identity.
/// Google's libraries find that identity the standard way: the metadata server on Compute Engine or GKE, or what
/// <c>GOOGLE_APPLICATION_CREDENTIALS</c> names.
/// </summary>
internal static class GcpSignIn
{
    /// <summary>Every Google Cloud API: the account's roles decide what a token may do, not its scope.</summary>
    public const string CloudPlatformScope = "https://www.googleapis.com/auth/cloud-platform";

    /// <summary>The token a session signs in with, and who that is, as a message names them.</summary>
    public static async Task<(string Token, string Who)> ForAsync(IssuedSession session, CancellationToken ct) => session switch
    {
        GcpTokenSession token => (token.AccessToken, $"the service account {token.ServiceAccount}"),
        GcpAmbientSession => (await AmbientTokenAsync([CloudPlatformScope], ct), "this worker's own Google identity"),
        _ => throw new InvalidOperationException($"{Article.CapitalBefore(session.GetType().Name)} does not sign in to Google.")
    };

    /// <summary>A token for the worker's own Google identity, or a refusal that says why there is none.</summary>
    public static async Task<string> AmbientTokenAsync(IReadOnlyList<string> scopes, CancellationToken ct)
    {
        GoogleCredential credential;

        try
        {
            credential = await GoogleCredential.GetApplicationDefaultAsync(ct);
        }
        catch (InvalidOperationException none)
        {
            throw new GcpSignInRefused(
                VerificationStatus.Unreachable,
                $"No Google identity answered on this worker ({FirstLine(none.Message)}). The worker's own identity works only "
                + "on Google Cloud, or where GOOGLE_APPLICATION_CREDENTIALS names one.");
        }

        try
        {
            return await ((ITokenAccess)credential.CreateScoped(scopes)).GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (TokenResponseException refused)
        {
            throw new GcpSignInRefused(
                VerificationStatus.Unauthorized,
                $"Google would not issue this worker's identity a token: {refused.Error?.ErrorDescription ?? FirstLine(refused.Message)}");
        }
        catch (HttpRequestException unanswered)
        {
            throw new GcpSignInRefused(VerificationStatus.Unreachable, $"Google did not answer: {FirstLine(unanswered.Message)}");
        }
    }

    private static string FirstLine(string message) => message.Split('\n', '\r')[0].Trim();
}

/// <summary>Why a step could not sign in to Google, as a check reports it.</summary>
internal sealed class GcpSignInRefused(VerificationStatus status, string message) : Exception(message)
{
    public VerificationStatus Status { get; } = status;
}
