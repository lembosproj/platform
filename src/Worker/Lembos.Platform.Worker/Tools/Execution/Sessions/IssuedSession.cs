using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// What the Orchestrator issued to reach one target for a step, one record per type of material (ADR011): AWS keys, a
/// kubeconfig, a cluster's API with a token or a client certificate, a Cloudflare token, an Azure managed identity or
/// service principal, or a Google identity or access token.
/// </summary>
/// <remarks>
/// Each reader matches the record it can use and refuses the others by name. A Terraform AWS provider uses an AWS
/// session, and helm uses a cluster's session. A reader does not look keys up in a map and guess what it was handed
/// from the keys it found.
/// </remarks>
internal abstract record IssuedSession(DateTimeOffset ExpiresAt)
{
    /// <summary>The session as the Orchestrator's client read it.</summary>
    public static IssuedSession From(IExecutionTargetSessionFields issued) => issued switch
    {
        IAwsSessionFields aws => new AwsSession(
            aws.Keys is { } keys ? new AwsKeys(keys.AccessKeyId, keys.SecretAccessKey, keys.SessionToken) : null,
            aws.DefaultRegion, aws.EmulatorUrl, aws.UsePathStyle, issued.ExpiresAt),
        IKubeconfigSessionFields kubeconfig => new KubeconfigSession(kubeconfig.Kubeconfig, issued.ExpiresAt),
        IKubeTokenSessionFields token => new KubeTokenSession(
            token.Host, token.CertificateAuthority, token.SkipsServerVerification, token.Namespace, token.Token,
            issued.ExpiresAt),
        IKubeClientCertificateSessionFields certificate => new KubeClientCertificateSession(
            certificate.Host, certificate.CertificateAuthority, certificate.SkipsServerVerification, certificate.Namespace,
            certificate.Certificate, certificate.Key, issued.ExpiresAt),
        ICloudflareSessionFields cloudflare => new CloudflareSession(cloudflare.Token, issued.ExpiresAt),
        IAzureAmbientSessionFields ambient => new AzureAmbientSession(
            ambient.ClientId, ambient.TenantId, Place(ambient.Subscription), issued.ExpiresAt),
        IGcpAmbientSessionFields ambient => new GcpAmbientSession(ambient.UniverseDomain, Place(ambient.Project), issued.ExpiresAt),
        IGcpTokenSessionFields token => new GcpTokenSession(
            token.AccessToken, token.ServiceAccount, Place(token.TokenProject)!, issued.ExpiresAt),
        IAzureServicePrincipalSessionFields principal => new AzureServicePrincipalSession(
            principal.PrincipalTenantId, principal.PrincipalClientId, principal.ClientSecret, principal.SignInUrl,
            Place(principal.Subscription), issued.ExpiresAt),
        _ => throw new InvalidOperationException(
            $"The Orchestrator issued a session this worker cannot read ({issued.GetType().Name}). Update the worker.")
    };

    private static AzureSubscriptionPlace? Place(IAzureSubscriptionPlaceFields? place) =>
        place is null ? null : new AzureSubscriptionPlace(place.SubscriptionId, place.Cloud, place.EmulatorUrl);

    private static GcpProjectPlace? Place(IGcpProjectPlaceFields? place) =>
        place is null ? null : new GcpProjectPlace(place.ProjectId, place.UniverseDomain, place.EmulatorUrl);
}

/// <summary>A session on an AWS account.</summary>
/// <param name="Keys">
/// What to sign with. Null for the ambient identity, where this worker's own identity is the credential.
/// </param>
/// <param name="DefaultRegion">
/// The region that a client signs for when nothing more specific names one: the default region of its partition.
/// </param>
/// <param name="EmulatorUrl">Where an emulator of AWS listens; null for AWS itself.</param>
internal sealed record AwsSession(
    AwsKeys? Keys,
    string? DefaultRegion,
    string? EmulatorUrl,
    bool UsePathStyle,
    DateTimeOffset ExpiresAt) : IssuedSession(ExpiresAt);

/// <param name="SessionToken">
/// Present for temporary keys, such as an assumed role's. Absent for an access key's own keys.
/// </param>
internal sealed record AwsKeys(string AccessKeyId, string SecretAccessKey, string? SessionToken);

/// <summary>A session on a cluster, in one of the shapes a kubeconfig is written from.</summary>
internal abstract record ClusterSession(DateTimeOffset ExpiresAt) : IssuedSession(ExpiresAt);

/// <summary>A whole kubeconfig: it names its server and carries its own trust.</summary>
internal sealed record KubeconfigSession(string Kubeconfig, DateTimeOffset ExpiresAt) : ClusterSession(ExpiresAt);

/// <summary>A cluster's API reached directly.</summary>
/// <param name="CertificateAuthority">
/// The CA the server is verified with, base64 PEM; null where a public CA signed its certificate.
/// </param>
/// <param name="SkipsServerVerification">
/// Whether the server is reached without verification. The Orchestrator sets this only for an emulator.
/// </param>
/// <param name="Namespace">
/// The namespace that work goes into when the target names one. Null means the cluster's default namespace.
/// </param>
internal abstract record KubeApiSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    DateTimeOffset ExpiresAt) : ClusterSession(ExpiresAt);

internal sealed record KubeTokenSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    string Token,
    DateTimeOffset ExpiresAt) : KubeApiSession(Host, CertificateAuthority, SkipsServerVerification, Namespace, ExpiresAt);

/// <param name="Certificate">The client certificate, PEM.</param>
/// <param name="Key">Its private key, PEM.</param>
internal sealed record KubeClientCertificateSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    string Certificate,
    string Key,
    DateTimeOffset ExpiresAt) : KubeApiSession(Host, CertificateAuthority, SkipsServerVerification, Namespace, ExpiresAt);

/// <summary>A Cloudflare API token, as itself.</summary>
internal sealed record CloudflareSession(string Token, DateTimeOffset ExpiresAt) : IssuedSession(ExpiresAt);

/// <summary>
/// A managed identity that this worker runs with. It has no secret, because Azure issues its tokens to the worker
/// itself.
/// </summary>
/// <param name="ClientId">An attached identity's client id; null for the worker's own.</param>
/// <param name="Subscription">The subscription a target's session is for; none for a credential's own check.</param>
internal sealed record AzureAmbientSession(
    string? ClientId,
    string? TenantId,
    AzureSubscriptionPlace? Subscription,
    DateTimeOffset ExpiresAt) : IssuedSession(ExpiresAt);

/// <summary>
/// The Google identity that this worker runs as. It has no secret, because Google issues its tokens to the worker
/// itself.
/// </summary>
/// <param name="UniverseDomain">The universe that the identity is in. Its tokens are valid in that universe.</param>
/// <param name="Project">The project a target's session is for; none for a credential's own check.</param>
internal sealed record GcpAmbientSession(string UniverseDomain, GcpProjectPlace? Project, DateTimeOffset ExpiresAt)
    : IssuedSession(ExpiresAt);

/// <summary>An access token the Orchestrator minted for a service account, from its key or by impersonation.</summary>
/// <param name="AccessToken">Lasts an hour, and Google's provider cannot renew it.</param>
internal sealed record GcpTokenSession(string AccessToken, string ServiceAccount, GcpProjectPlace Project, DateTimeOffset ExpiresAt)
    : IssuedSession(ExpiresAt);

/// <summary>Which project a Google session is for, and where it is.</summary>
/// <param name="EmulatorUrl">An emulator of Google; null for Google itself.</param>
internal sealed record GcpProjectPlace(string ProjectId, string UniverseDomain, string? EmulatorUrl);

/// <summary>Which subscription an Azure session is for, and where it is.</summary>
/// <param name="Cloud">As the Azure providers write it — <c>public</c>, <c>usgovernment</c>, <c>china</c>.</param>
/// <param name="EmulatorUrl">An emulator of Azure; null for Azure itself.</param>
internal sealed record AzureSubscriptionPlace(string SubscriptionId, string Cloud, string? EmulatorUrl);

/// <summary>An Azure service principal and its client secret, with where it signs in.</summary>
/// <param name="SignInUrl">Its cloud's Entra sign-in host, or an emulator of it.</param>
internal sealed record AzureServicePrincipalSession(
    string TenantId,
    string ClientId,
    string ClientSecret,
    string SignInUrl,
    AzureSubscriptionPlace? Subscription,
    DateTimeOffset ExpiresAt) : IssuedSession(ExpiresAt);

/// <summary>How this worker reaches a managed identity it carries.</summary>
internal static class AzureWorkerIdentity
{
    /// <summary>What AKS sets where a pod's service account is federated with a managed identity.</summary>
    public const string FederatedTokenFile = "AZURE_FEDERATED_TOKEN_FILE";

    /// <summary>
    /// Whether the worker reaches it through AKS workload identity, rather than the machine's own managed identity
    /// endpoint.
    /// </summary>
    public static bool OnAks => Environment.GetEnvironmentVariable(FederatedTokenFile) is { Length: > 0 };
}
