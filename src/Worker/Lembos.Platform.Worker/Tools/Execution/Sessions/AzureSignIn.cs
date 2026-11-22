using Azure.Core;
using Azure.Identity;
using Lembos.Core;
namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>How the worker signs in to Azure with what a session holds, as a run's provider would.</summary>
internal static class AzureSignIn
{
    /// <summary>
    /// The scope that a token for <paramref name="resource"/> is asked for: a cloud's Resource Manager, a storage
    /// account, or an emulator of either.
    /// </summary>
    public static string ScopeOf(string resource) => $"{resource.TrimEnd('/')}/.default";

    /// <summary>
    /// Entra's own sign-in hosts, which need no discovery. Any other host is an emulator, which serves no discovery.
    /// </summary>
    private static readonly string[] KnownHosts =
        ["login.microsoftonline.com", "login.microsoftonline.us", "login.chinacloudapi.cn"];

    /// <summary>
    /// The credential for a session, and who it signs in as. A managed identity signs in through AKS workload
    /// identity when the worker finds AKS's token file, and otherwise through the machine's own endpoint. A service
    /// principal signs in by its secret, at its cloud's sign-in host or an emulator's.
    /// </summary>
    public static (TokenCredential Credential, string Who) For(IssuedSession session) => session switch
    {
        AzureAmbientSession ambient => (
            AzureWorkerIdentity.OnAks
                ? new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions
                {
                    ClientId = ambient.ClientId ?? Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"),
                    TenantId = ambient.TenantId ?? Environment.GetEnvironmentVariable("AZURE_TENANT_ID")
                })
                : new ManagedIdentityCredential(ambient.ClientId is { } attached
                    ? ManagedIdentityId.FromUserAssignedClientId(attached)
                    : ManagedIdentityId.SystemAssigned),
            ambient.ClientId is { } clientId ? $"the managed identity {clientId}" : "this worker's own managed identity"),
        AzureServicePrincipalSession principal => (
            new ClientSecretCredential(
                principal.TenantId, principal.ClientId, principal.ClientSecret,
                new ClientSecretCredentialOptions
                {
                    AuthorityHost = new Uri(principal.SignInUrl),
                    DisableInstanceDiscovery = !KnownHosts.Contains(new Uri(principal.SignInUrl).Host)
                }),
            $"the service principal {principal.ClientId}"),
        _ => throw new InvalidOperationException($"{Article.CapitalBefore(session.GetType().Name)} signs nothing in to Azure.")
    };

    public static string FirstLine(string message) => message.Split('\n', '\r')[0].Trim();
}
