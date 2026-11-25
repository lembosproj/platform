using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using IHttpClientFactory = System.Net.Http.IHttpClientFactory;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>A credential to an AKS cluster's API, as one of the two exchanges issues it (ADR011).</summary>
/// <param name="Token">A bearer token. Null where a client certificate signs in instead.</param>
/// <param name="CertificateAuthority">The cluster's CA from its kubeconfig, base64, where Azure gave one.</param>
internal sealed record AksCredential(
    string? Token,
    string? Certificate,
    string? Key,
    string? CertificateAuthority,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// The two ways the Orchestrator reaches an AKS cluster through its parent subscription's identity: an Entra token for
/// the cluster's API, or the cluster's admin credential from Resource Manager. Neither is stored.
/// </summary>
internal sealed class AksAccess(IHttpClientFactory clients)
{
    /// <summary>
    /// The application every AKS cluster with Entra sign-in accepts tokens for. Microsoft gives it the same id in every
    /// tenant, so a token for it says nothing about which cluster; the cluster's role bindings decide what it may do.
    /// </summary>
    public const string ServerApplicationScope = "6dae42f8-4368-4678-94ff-3960e28e3630/.default";

    /// <summary>The Resource Manager version the admin credential is asked with.</summary>
    private const string ApiVersion = "2024-09-01";

    /// <summary>
    /// Entra's own sign-in hosts, which need no discovery. Any other host is an emulator, which serves no discovery.
    /// </summary>
    private static readonly string[] KnownHosts =
        ["login.microsoftonline.com", "login.microsoftonline.us", "login.chinacloudapi.cn"];

    public async Task<AksCredential> EntraTokenAsync(ExecutionTargetSession subscription, CancellationToken ct)
    {
        var token = await TokenAsync(subscription, ServerApplicationScope, "the cluster's API", ct);
        return new AksCredential(token.Token, null, null, null, token.ExpiresOn);
    }

    /// <summary>
    /// The cluster's admin kubeconfig, which Resource Manager hands to an identity that may list the cluster's admin
    /// credential, read for the user it signs in as.
    /// </summary>
    /// <remarks>
    /// Its certificate is the cluster's and lasts as long as the cluster's CA, so the session that carries it is
    /// bounded by the platform instead. A cluster with Entra sign-in and local accounts turned off refuses here.
    /// </remarks>
    public async Task<AksCredential> AdminCredentialAsync(
        ExecutionTargetSession subscription,
        AzureSubscriptionConnection connection,
        AksCluster cluster,
        CancellationToken ct)
    {
        var resourceManager = (connection.EmulatorUrl ?? connection.Cloud.ResourceManagerUrl()).TrimEnd('/');
        var token = await TokenAsync(subscription, $"{resourceManager}/.default", "Resource Manager", ct);

        var url = $"{resourceManager}/subscriptions/{connection.SubscriptionId}"
                  + $"/resourceGroups/{Uri.EscapeDataString(cluster.ResourceGroup)}"
                  + $"/providers/Microsoft.ContainerService/managedClusters/{Uri.EscapeDataString(cluster.ClusterName)}"
                  + $"/listClusterAdminCredential?api-version={ApiVersion}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        HttpResponseMessage response;

        try
        {
            response = await clients.CreateClient(CredentialBroker.HttpClientName).SendAsync(request, ct);
        }
        catch (HttpRequestException unanswered)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Unreachable, $"Resource Manager did not answer at {resourceManager}: {unanswered.Message}");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new CredentialRefusedException(
                    response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        ? VerificationStatus.Unauthorized
                        : VerificationStatus.Misconfigured,
                    $"Resource Manager gave no admin credential for the AKS cluster {cluster.ClusterName} in "
                    + $"{cluster.ResourceGroup}: {(int)response.StatusCode} {response.ReasonPhrase}. The identity needs "
                    + "the Azure Kubernetes Service Cluster Admin Role, and the cluster its local accounts.");
            }

            var listed = await response.Content.ReadFromJsonAsync<CredentialResults>(ct);

            var kubeconfig = listed?.Kubeconfigs?.FirstOrDefault()?.Value
                ?? throw new CredentialRefusedException(
                    VerificationStatus.Misconfigured,
                    $"Resource Manager answered for the AKS cluster {cluster.ClusterName} with no kubeconfig.");

            return Read(Encoding.UTF8.GetString(Convert.FromBase64String(kubeconfig)), cluster.ClusterName);
        }
    }

    /// <summary>The first user and cluster of an admin kubeconfig, which is all Azure puts in one.</summary>
    internal static AksCredential Read(string kubeconfig, string clusterName)
    {
        var config = new DeserializerBuilder()
            .WithNamingConvention(HyphenatedNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build()
            .Deserialize<Kubeconfig>(kubeconfig);

        var user = config?.Users?.FirstOrDefault()?.User;
        var authority = config?.Clusters?.FirstOrDefault()?.Cluster?.CertificateAuthorityData;

        // A certificate where there is one: the token beside it in an admin kubeconfig is the same admin's, and either
        // signs in, but a certificate is what a cluster with local accounts always accepts.
        if (user is { ClientCertificateData: { Length: > 0 } certificate, ClientKeyData: { Length: > 0 } key })
            return new AksCredential(null, Pem(certificate), Pem(key), authority, null);

        if (user is { Token: { Length: > 0 } token })
            return new AksCredential(token, null, null, authority, null);

        throw new CredentialRefusedException(
            VerificationStatus.Misconfigured,
            $"The admin kubeconfig of the AKS cluster {clusterName} names no client certificate and no token. A cluster "
            + "with Entra sign-in is reached by AksEntraTokenExchange instead.");

        static string Pem(string data) => Encoding.UTF8.GetString(Convert.FromBase64String(data));
    }

    /// <summary>
    /// A token from the subscription's identity: its service principal, at its cloud's sign-in host or an emulator's,
    /// or the Orchestrator's own managed identity.
    /// </summary>
    private static async Task<AccessToken> TokenAsync(
        ExecutionTargetSession subscription,
        string scope,
        string audience,
        CancellationToken ct)
    {
        var (credential, who) = SignIn(subscription);

        try
        {
            return await credential.GetTokenAsync(new TokenRequestContext([scope]), ct);
        }
        catch (AuthenticationFailedException refused)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Unauthorized,
                $"Entra gave {who} no token for {audience}: {refused.Message.Split('\n', '\r')[0].Trim()}");
        }
    }

    private static (TokenCredential Credential, string Who) SignIn(ExecutionTargetSession subscription) => subscription switch
    {
        AzureServicePrincipalSession principal => (
            new ClientSecretCredential(
                principal.TenantId, principal.ClientId, principal.ClientSecret,
                new ClientSecretCredentialOptions
                {
                    AuthorityHost = new Uri(principal.SignInUrl),
                    DisableInstanceDiscovery = !KnownHosts.Contains(new Uri(principal.SignInUrl).Host)
                }),
            $"the service principal {principal.ClientId}"),
        // The Orchestrator's own identity, as an EKS exchange signs with the Orchestrator's own AWS chain: the
        // exchange happens here, and the Worker is handed only what it yields.
        AzureAmbientSession ambient => (
            Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is { Length: > 0 }
                ? new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions
                {
                    ClientId = ambient.ClientId ?? Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"),
                    TenantId = ambient.TenantId ?? Environment.GetEnvironmentVariable("AZURE_TENANT_ID")
                })
                : new ManagedIdentityCredential(ambient.ClientId is { } attached
                    ? ManagedIdentityId.FromUserAssignedClientId(attached)
                    : ManagedIdentityId.SystemAssigned),
            ambient.ClientId is { } clientId ? $"the managed identity {clientId}" : "the Orchestrator's own managed identity"),
        _ => throw new OrchestratorDomainException(
            $"{Article.CapitalBefore(subscription.GetType().Name)} does not sign in to Azure.")
    };

    private sealed record CredentialResults(
        [property: JsonPropertyName("kubeconfigs")] IReadOnlyList<CredentialResult>? Kubeconfigs);

    private sealed record CredentialResult(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("value")] string? Value);

    private sealed class Kubeconfig
    {
        public List<NamedCluster>? Clusters { get; set; }
        public List<NamedUser>? Users { get; set; }
    }

    private sealed class NamedCluster
    {
        public ClusterEntry? Cluster { get; set; }
    }

    private sealed class ClusterEntry
    {
        public string? CertificateAuthorityData { get; set; }
    }

    private sealed class NamedUser
    {
        public UserEntry? User { get; set; }
    }

    private sealed class UserEntry
    {
        public string? ClientCertificateData { get; set; }
        public string? ClientKeyData { get; set; }
        public string? Token { get; set; }
    }
}
