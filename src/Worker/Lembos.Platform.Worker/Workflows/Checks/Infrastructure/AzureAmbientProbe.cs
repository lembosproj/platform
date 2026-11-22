using Azure.Core;
using Azure.Identity;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Whether Azure issues this worker a token for the managed identity a credential names, as a run would ask for one.
/// </summary>
/// <remarks>
/// Asked here because the identity belongs to the worker, so the Orchestrator cannot ask with it. Outside Azure nothing
/// answers, and that is the result.
/// </remarks>
internal static class AzureAmbientProbe
{
    public static async Task<ProbeResult> ProbeAsync(AzureAmbientSession session, CancellationToken ct)
    {
        var (credential, who) = AzureSignIn.For(session);

        try
        {
            // The public cloud's: an identity names no cloud of its own, and the machine's endpoint issues for its own.
            await credential.GetTokenAsync(
                new TokenRequestContext([AzureSignIn.ScopeOf(AzureCloud.Public.ResourceManagerUrl())]), ct);

            return new ProbeResult(
                VerificationStatus.Reachable, $"Azure issued {who} a token for Azure Resource Manager.", session.ClientId);
        }
        catch (CredentialUnavailableException unavailable)
        {
            return new ProbeResult(
                VerificationStatus.Unreachable,
                $"No managed identity answered on this worker ({AzureSignIn.FirstLine(unavailable.Message)}). A managed "
                + "identity works only for a worker running in Azure with it attached.");
        }
        catch (AuthenticationFailedException failed)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized, $"Azure would not issue {who} a token: {AzureSignIn.FirstLine(failed.Message)}");
        }
    }
}
