namespace Lembos.Core.Infrastructure;

/// <summary>How the platform proves who it is to an <c>ExecutionTarget</c>.</summary>
/// <remarks>
/// One flat enum rather than one per cloud, so that <c>ExecutionTargetTypeRules.Allows</c> is the one place that says
/// which method is allowed for which target type.
/// </remarks>
public enum CredentialMethod
{
    /// <summary>An access key id and secret, optionally with a session token.</summary>
    AwsStaticKeys = 1,

    /// <summary>A role the platform assumes, optionally with an external id.</summary>
    AwsAssumeRole = 2,

    /// <summary>Whatever the worker's own environment carries — instance profile, or IRSA.</summary>
    AwsAmbient = 3,

    /// <summary>An Entra app's service principal, which signs in with its client secret.</summary>
    AzureServicePrincipal = 4,

    /// <summary>
    /// A managed identity the worker's own environment carries — one attached to it, named by its client id, or the
    /// worker's own.
    /// </summary>
    AzureAmbient = 5,

    /// <summary>A Google service account's key, which the platform exchanges for a short-lived access token.</summary>
    GcpServiceAccountKey = 6,

    /// <summary>A Google service account the platform impersonates from its own Google identity.</summary>
    GcpImpersonation = 7,

    /// <summary>
    /// The Google identity the worker's own environment carries — a Compute Engine or GKE service account.
    /// </summary>
    GcpAmbient = 8,

    KubeConfig = 9,

    /// <summary>A service-account bearer token, alongside the server URL and CA on the connection.</summary>
    KubeServiceAccountToken = 10,

    KubeClientCertificate = 11,

    /// <summary>
    /// An EKS cluster reached through its parent AWS account: the broker opens the account's session and creates a
    /// cluster token from it. Nothing is stored. The only credential is the parent's.
    /// </summary>
    /// <remarks>
    /// Only a <b>generated</b> target uses it: a cluster that an environment blueprint built, reached through the
    /// registered account it was provisioned into (ADR011).
    /// </remarks>
    EksIamTokenExchange = 12,

    /// <summary>A Cloudflare API token, owned by an account or by a user.</summary>
    CloudflareApiToken = 13
}
