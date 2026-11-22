using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;

/// <summary>
/// Turns a target's credential into something a step can actually use, for a bounded time.
/// </summary>
/// <remarks>
/// This is why long-lived material never leaves this process. STS turns a role into temporary keys. Static keys pass
/// through with a declared expiry, which is the degenerate case rather than a special one.
/// </remarks>
public interface IExecutionTargetSessionBroker
{
    /// <param name="parent">
    /// For a generated target, the target it is reached through. Null for a target that names its own credential.
    /// </param>
    /// <param name="credential">
    /// What it authenticates with: the credential <paramref name="target"/> names, or <paramref name="parent"/>'s.
    /// </param>
    Task<ExecutionTargetSession> IssueAsync(
        ExecutionTarget target,
        ExecutionTarget? parent,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct = default);

    /// <summary>
    /// A session for an AWS or Kubernetes credential that has no target behind it (ADR018). It is for the credential's
    /// own check, and it is presented where the credential's identity says it was issued.
    /// </summary>
    Task<ExecutionTargetSession> IssueForCredentialAsync(
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct = default);
}

/// <summary>
/// Short-lived material a step reaches a target with, and when it stops working. Each type of material has a record.
/// </summary>
/// <remarks>
/// A record per type of material rather than a map of environment variables that a reader looks up by key. In a map, a
/// key spelt wrong or left out gives a session that a tool cannot use, and this is found only when the tool runs. A
/// reader would also have to guess what it was handed from the keys that are there. Each reader matches the record it
/// can use, and refuses the others by name.
/// </remarks>
public abstract record ExecutionTargetSession(DateTimeOffset ExpiresAt);

/// <summary>A session on an AWS account: the keys to sign with, and where to send calls.</summary>
/// <param name="Keys">
/// What to sign with. None for the ambient identity, where the worker's own instance profile or IRSA is the credential.
/// </param>
/// <param name="DefaultRegion">
/// The region a client signs for when nothing more specific is given: the partition's own region, where STS is asked.
/// </param>
/// <param name="EmulatorUrl">Where an emulator that replaces AWS listens. Null for AWS itself.</param>
/// <param name="UsePathStyle">
/// Whether S3 is addressed by path rather than by a bucket's own host, as an emulator needs.
/// </param>
public sealed record AwsSession(
    AwsSessionKeys? Keys,
    string? DefaultRegion,
    string? EmulatorUrl,
    bool UsePathStyle,
    DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);

/// <summary>Keys an AWS session signs with.</summary>
/// <param name="SessionToken">
/// Present for temporary keys, such as an assumed role's. Absent for an access key's own keys.
/// </param>
public sealed record AwsSessionKeys(string AccessKeyId, string SecretAccessKey, string? SessionToken = null);

/// <summary>A whole kubeconfig: it names its server and carries its own trust.</summary>
public sealed record KubeconfigSession(string Kubeconfig, DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);

/// <summary>
/// A cluster's API reached directly: its server, how that server is verified, and the namespace work lands in.
/// </summary>
/// <param name="CertificateAuthority">
/// The CA that the server's certificate is verified with, as base64 PEM. Null where a public CA signed it and the
/// system's roots verify it.
/// </param>
/// <param name="SkipsServerVerification">
/// Whether the server is reached unverified. True only for an emulator that presents a certificate nothing has signed.
/// </param>
/// <param name="Namespace">
/// The namespace work lands in, where the target names one. When null, work lands in the cluster's default namespace.
/// </param>
public abstract record KubeApiSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);

/// <summary>
/// A cluster's API reached with a bearer token: a service account's token, or one minted for an EKS cluster.
/// </summary>
public sealed record KubeTokenSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    string Token,
    DateTimeOffset ExpiresAt) : KubeApiSession(Host, CertificateAuthority, SkipsServerVerification, Namespace, ExpiresAt);

/// <summary>A cluster's API reached with a client certificate and its key, both PEM.</summary>
public sealed record KubeClientCertificateSession(
    string Host,
    string? CertificateAuthority,
    bool SkipsServerVerification,
    string? Namespace,
    string Certificate,
    string Key,
    DateTimeOffset ExpiresAt) : KubeApiSession(Host, CertificateAuthority, SkipsServerVerification, Namespace, ExpiresAt);

/// <summary>A Cloudflare API token, passed on as it is: Cloudflare issues nothing shorter-lived from it.</summary>
/// <param name="ExpiresAt">When the platform stops trusting what it handed over, not when Cloudflare does.</param>
public sealed record CloudflareSession(string Token, DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);

/// <summary>
/// A managed identity that the worker runs with, named so that the step signs in as it. It carries no secret, because
/// Azure issues its tokens to the worker itself.
/// </summary>
/// <param name="ClientId">An attached identity's client id. Null for the worker's own identity.</param>
/// <param name="TenantId">The tenant it is in, when the credential names one.</param>
/// <param name="Subscription">The subscription a target's session is for. None for a credential's own check.</param>
public sealed record AzureAmbientSession(
    string? ClientId,
    string? TenantId,
    AzureSubscriptionPlace? Subscription,
    DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);

/// <summary>
/// The Google identity that the worker runs as. The step asks this identity for its tokens. It carries no secret,
/// because Google issues the tokens to the worker itself.
/// </summary>
/// <param name="UniverseDomain">The universe the identity is in, which its tokens are valid for.</param>
/// <param name="Project">The project a target's session is for. None for a credential's own check.</param>
public sealed record GcpAmbientSession(string UniverseDomain, GcpProjectPlace? Project, DateTimeOffset ExpiresAt)
    : ExecutionTargetSession(ExpiresAt);

/// <summary>
/// An access token for a service account, minted here from its key or by impersonation, so that neither the key nor the
/// Orchestrator's own identity leaves this process. Google's provider takes the token as it is and cannot renew it.
/// </summary>
/// <param name="ServiceAccount">The account the token acts as.</param>
/// <param name="ExpiresAt">The token's own expiry, or the lifetime asked for where that is sooner.</param>
public sealed record GcpTokenSession(string AccessToken, string ServiceAccount, GcpProjectPlace Project, DateTimeOffset ExpiresAt)
    : ExecutionTargetSession(ExpiresAt);

/// <summary>Which project a Google session is for, and where it is: what a provider block is written against.</summary>
/// <param name="UniverseDomain">
/// The universe the project is in, which the provider takes as <c>universe_domain</c>.
/// </param>
/// <param name="EmulatorUrl">An emulator that replaces Google. Null for Google itself.</param>
public sealed record GcpProjectPlace(string ProjectId, string UniverseDomain, string? EmulatorUrl);

/// <summary>
/// Which subscription an Azure session is for, and where it is: what a provider block is written against.
/// </summary>
/// <param name="Cloud">The cloud as the provider writes it — <c>public</c>, <c>usgovernment</c>, <c>china</c>.</param>
/// <param name="EmulatorUrl">An emulator that replaces Azure. Null for Azure itself.</param>
public sealed record AzureSubscriptionPlace(string SubscriptionId, string Cloud, string? EmulatorUrl);

/// <summary>
/// An Azure service principal, passed on as it is, and where it signs in. The Azure provider takes no token instead.
/// </summary>
/// <param name="SignInUrl">
/// Where Entra signs it in: the sign-in URL of the subscription's cloud, or of an emulator that replaces that cloud.
/// </param>
/// <param name="Subscription">The subscription the session is for. A target's session always has one.</param>
public sealed record AzureServicePrincipalSession(
    string TenantId,
    string ClientId,
    string ClientSecret,
    string SignInUrl,
    AzureSubscriptionPlace? Subscription,
    DateTimeOffset ExpiresAt) : ExecutionTargetSession(ExpiresAt);
