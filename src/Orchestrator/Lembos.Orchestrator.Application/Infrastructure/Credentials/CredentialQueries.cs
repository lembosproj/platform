using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Credentials;

// ── Read models ──

/// <summary>
/// What every credential has, whatever its type. A read store gathers it once, and the type's own model adds its
/// identity's fields to it.
/// </summary>
public sealed record CredentialBasics(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    string Type,
    string Provider,
    string Issuer,
    CredentialOriginModel Origin,
    string? Description,
    Guid OwnerId,
    AuditDto Audit,
    IReadOnlyList<string> Purposes,
    IReadOnlyList<CredentialSourceAccessModel> SourceAccess,
    CredentialDirectoryUseModel? Directory,
    CredentialIdentityCheckModel IdentityCheck,
    bool CanBeChecked);

/// <summary>
/// A credential as a reader sees it: who it authenticates as, what it may be used for and how those uses went. It never
/// holds the secret. There is one record type per credential type, each with its identity's own fields.
/// </summary>
public abstract record CredentialModel
{
    private readonly CredentialBasics _basics;

    private protected CredentialModel(CredentialBasics basics) => _basics = basics;

    public Guid Id => _basics.Id;

    public string Namespace => _basics.Namespace;

    public string Name => _basics.Name;

    public string QualifiedName => _basics.QualifiedName;

    /// <summary>
    /// A <c>CredentialType</c>: <c>HttpsToken</c>, <c>GitHubApp</c>, <c>SshKey</c>, <c>GitLabToken</c>,
    /// <c>EntraApp</c>, <c>AwsAccessKey</c>, <c>AwsRole</c>, <c>AwsAmbient</c>, <c>KubeConfig</c>, <c>KubeToken</c>,
    /// <c>KubeClientCertificate</c>, <c>CloudflareApiToken</c>, <c>AzureServicePrincipal</c>, <c>AzureAmbient</c>,
    /// <c>GcpServiceAccountKey</c>, <c>GcpImpersonation</c>, <c>GcpAmbient</c>, <c>OktaToken</c>, <c>SlackApp</c>,
    /// <c>SmtpRelay</c>, <c>SigningKey</c> or <c>TeamsBot</c>.
    /// </summary>
    public string Type => _basics.Type;

    /// <summary>
    /// The <c>CredentialProvider</c> that its type belongs to, such as <c>Git</c>, <c>GitHub</c> or <c>Aws</c>. Lists
    /// group credentials by it.
    /// </summary>
    public string Provider => _basics.Provider;

    /// <summary>Where it was issued, which is where its own check presents it.</summary>
    public string Issuer => _basics.Issuer;

    /// <summary>Where it is declared, which decides who changes it. Read with a fragment per origin.</summary>
    public CredentialOriginModel Origin => _basics.Origin;

    public string? Description => _basics.Description;

    public Guid OwnerId => _basics.OwnerId;

    public AuditDto Audit => _basics.Audit;

    /// <summary>The <c>CredentialPurpose</c> values it allows, such as <c>SourceAccess</c>.</summary>
    public IReadOnlyList<string> Purposes => _basics.Purposes;

    /// <summary>The sources it opens, one entry per type of source.</summary>
    public IReadOnlyList<CredentialSourceAccessModel> SourceAccess => _basics.SourceAccess;

    /// <summary>Whether it reads the platform's directory, and how the last read went.</summary>
    public CredentialDirectoryUseModel? Directory => _basics.Directory;

    public CredentialIdentityCheckModel IdentityCheck => _basics.IdentityCheck;

    /// <summary>
    /// Whether a check can ask anything about it. False for a webhook's signing key, because no issuer exists to ask.
    /// </summary>
    public bool CanBeChecked => _basics.CanBeChecked;
}

/// <summary>A username and a token or password, presented over HTTPS.</summary>
public sealed record HttpsTokenCredentialModel : CredentialModel
{
    public HttpsTokenCredentialModel(CredentialBasics basics, string username, string url) : base(basics) =>
        (Username, Url) = (username, url);

    public string Username { get; }

    /// <summary>The host that issued it — a git host, or a registry.</summary>
    public string Url { get; }
}

/// <summary>A private key, presented over SSH.</summary>
public sealed record SshKeyCredentialModel : CredentialModel
{
    public SshKeyCredentialModel(CredentialBasics basics, string user, string host, string hostKeyFingerprint)
        : base(basics) => (User, Host, HostKeyFingerprint) = (user, host, hostKeyFingerprint);

    public string User { get; }

    public string Host { get; }

    /// <summary>The SSH host key the server must present, as <c>SHA256:…</c>.</summary>
    public string HostKeyFingerprint { get; }
}

/// <summary>A GitHub App, whose key never leaves the Orchestrator.</summary>
public sealed record GitHubAppCredentialModel : CredentialModel
{
    public GitHubAppCredentialModel(CredentialBasics basics, string appId, string apiUrl) : base(basics) =>
        (AppId, ApiUrl) = (appId, apiUrl);

    public string AppId { get; }

    public string ApiUrl { get; }
}

/// <summary>A GitLab access token.</summary>
public sealed record GitLabTokenCredentialModel : CredentialModel
{
    public GitLabTokenCredentialModel(CredentialBasics basics, string url) : base(basics) => Url = url;

    public string Url { get; }
}

/// <summary>An Okta API token.</summary>
public sealed record OktaTokenCredentialModel : CredentialModel
{
    public OktaTokenCredentialModel(CredentialBasics basics, string url) : base(basics) => Url = url;

    public string Url { get; }
}

/// <summary>A Microsoft Entra application.</summary>
public sealed record EntraAppCredentialModel : CredentialModel
{
    public EntraAppCredentialModel(CredentialBasics basics, string tenantId, string clientId) : base(basics) =>
        (TenantId, ClientId) = (tenantId, clientId);

    public string TenantId { get; }

    public string ClientId { get; }
}

public sealed record AwsAccessKeyCredentialModel : CredentialModel
{
    public AwsAccessKeyCredentialModel(
        CredentialBasics basics, string accessKeyId, AwsPartition partition, string? emulatorUrl) : base(basics) =>
        (AccessKeyId, Partition, EmulatorUrl) = (accessKeyId, partition, emulatorUrl);

    public string AccessKeyId { get; }

    /// <summary>Which of AWS's clouds it was issued in. A target in another partition does not accept it.</summary>
    public AwsPartition Partition { get; }

    /// <summary>An emulator that the credential's check asks instead of AWS. Null for AWS itself.</summary>
    public string? EmulatorUrl { get; }
}

/// <summary>An AWS role, assumed for each session.</summary>
public sealed record AwsRoleCredentialModel : CredentialModel
{
    public AwsRoleCredentialModel(
        CredentialBasics basics, string roleArn, string? externalId, AwsPartition partition, string? emulatorUrl)
        : base(basics) => (RoleArn, ExternalId, Partition, EmulatorUrl) = (roleArn, externalId, partition, emulatorUrl);

    public string RoleArn { get; }

    /// <summary>The external id that the role's trust policy asks for. AWS says it is not a secret.</summary>
    public string? ExternalId { get; }

    /// <summary>The partition its ARN names.</summary>
    public AwsPartition Partition { get; }

    public string? EmulatorUrl { get; }
}

/// <summary>The identity of the process that a tool step runs in.</summary>
public sealed record AwsAmbientCredentialModel : CredentialModel
{
    public AwsAmbientCredentialModel(CredentialBasics basics, AwsPartition partition, string? emulatorUrl)
        : base(basics) => (Partition, EmulatorUrl) = (partition, emulatorUrl);

    public AwsPartition Partition { get; }

    public string? EmulatorUrl { get; }
}

/// <summary>A whole kubeconfig. It names its cluster itself, so the model has no other fields.</summary>
public sealed record KubeConfigCredentialModel : CredentialModel
{
    public KubeConfigCredentialModel(CredentialBasics basics) : base(basics) { }
}

/// <summary>A Kubernetes service account's token.</summary>
public sealed record KubeTokenCredentialModel : CredentialModel
{
    public KubeTokenCredentialModel(CredentialBasics basics, string serverUrl, string? certificateAuthority)
        : base(basics) => (ServerUrl, CertificateAuthority) = (serverUrl, certificateAuthority);

    public string ServerUrl { get; }

    /// <summary>The server's CA, base64 PEM, when no public CA signed its certificate.</summary>
    public string? CertificateAuthority { get; }
}

public sealed record KubeClientCertificateCredentialModel : CredentialModel
{
    public KubeClientCertificateCredentialModel(
        CredentialBasics basics, string certificate, string serverUrl, string? certificateAuthority) : base(basics) =>
        (Certificate, ServerUrl, CertificateAuthority) = (certificate, serverUrl, certificateAuthority);

    /// <summary>The client certificate, PEM. It is public. Its private key is the secret.</summary>
    public string Certificate { get; }

    public string ServerUrl { get; }

    public string? CertificateAuthority { get; }
}

/// <summary>A Cloudflare API token, owned by an account or by a user.</summary>
public sealed record CloudflareApiTokenCredentialModel : CredentialModel
{
    public CloudflareApiTokenCredentialModel(CredentialBasics basics, string? accountId) : base(basics) =>
        AccountId = accountId;

    /// <summary>The account that owns the token. Null for a token that a user owns.</summary>
    public string? AccountId { get; }
}

/// <summary>An Entra app's service principal and its client secret.</summary>
public sealed record AzureServicePrincipalCredentialModel : CredentialModel
{
    public AzureServicePrincipalCredentialModel(CredentialBasics basics, string tenantId, string clientId, string? emulatorUrl)
        : base(basics) => (TenantId, ClientId, EmulatorUrl) = (tenantId, clientId, emulatorUrl);

    public string TenantId { get; }

    public string ClientId { get; }

    /// <summary>
    /// An emulator that the credential's check asks instead of Entra and Azure. Null for Azure itself.
    /// </summary>
    public string? EmulatorUrl { get; }
}

/// <summary>A managed identity the worker runs with.</summary>
public sealed record AzureAmbientCredentialModel : CredentialModel
{
    public AzureAmbientCredentialModel(CredentialBasics basics, string? clientId, string? tenantId) : base(basics) =>
        (ClientId, TenantId) = (clientId, tenantId);

    /// <summary>An attached identity's client id. Null for the worker's own identity.</summary>
    public string? ClientId { get; }

    public string? TenantId { get; }
}

/// <summary>A Google service account and its key.</summary>
public sealed record GcpServiceAccountKeyCredentialModel : CredentialModel
{
    public GcpServiceAccountKeyCredentialModel(
        CredentialBasics basics, string serviceAccount, string universeDomain, string? emulatorUrl)
        : base(basics) => (ServiceAccount, UniverseDomain, EmulatorUrl) = (serviceAccount, universeDomain, emulatorUrl);

    /// <summary>The email of the account that the key is for.</summary>
    public string ServiceAccount { get; }

    public string UniverseDomain { get; }

    /// <summary>An emulator that the credential's check asks instead of Google. Null for Google itself.</summary>
    public string? EmulatorUrl { get; }
}

/// <summary>A Google service account the Orchestrator impersonates from its own Google identity.</summary>
public sealed record GcpImpersonationCredentialModel : CredentialModel
{
    public GcpImpersonationCredentialModel(
        CredentialBasics basics, string serviceAccount, string universeDomain, string? emulatorUrl)
        : base(basics) => (ServiceAccount, UniverseDomain, EmulatorUrl) = (serviceAccount, universeDomain, emulatorUrl);

    /// <summary>The email of the impersonated account.</summary>
    public string ServiceAccount { get; }

    public string UniverseDomain { get; }

    /// <summary>An emulator that the credential's check asks instead of Google. Null for Google itself.</summary>
    public string? EmulatorUrl { get; }
}

/// <summary>The Google identity the worker runs as.</summary>
public sealed record GcpAmbientCredentialModel : CredentialModel
{
    public GcpAmbientCredentialModel(CredentialBasics basics, string universeDomain) : base(basics) =>
        UniverseDomain = universeDomain;

    public string UniverseDomain { get; }
}

/// <summary>A Slack app's bot token. The token itself names its workspace, so the model has no other fields.</summary>
public sealed record SlackAppCredentialModel : CredentialModel
{
    public SlackAppCredentialModel(CredentialBasics basics) : base(basics) { }
}

public sealed record TeamsBotCredentialModel : CredentialModel
{
    public TeamsBotCredentialModel(CredentialBasics basics, string appId, string tenantId) : base(basics) =>
        (AppId, TenantId) = (appId, tenantId);

    public string AppId { get; }

    public string TenantId { get; }
}

/// <summary>A mail relay.</summary>
public sealed record SmtpRelayCredentialModel : CredentialModel
{
    public SmtpRelayCredentialModel(CredentialBasics basics, string url, MailSecurity security, string? username)
        : base(basics) => (Url, Security, Username) = (url, security, username);

    public string Url { get; }

    public MailSecurity Security { get; }

    /// <summary>The relay's login, when it asks for one.</summary>
    public string? Username { get; }
}

/// <summary>A key the platform generated to sign one webhook's deliveries.</summary>
public sealed record SigningKeyCredentialModel : CredentialModel
{
    public SigningKeyCredentialModel(CredentialBasics basics) : base(basics) { }
}

// ── Where a credential is declared, one shape per origin ──

/// <summary>Where a credential is declared, which decides who changes it. Read with a fragment per origin.</summary>
public abstract record CredentialOriginModel
{
    /// <summary>
    /// Whether it is changed here. True for a credential registered in the Portal. False for one that the
    /// installation's configuration declares, because only the configuration changes it.
    /// </summary>
    public abstract bool IsEditable { get; }
}

/// <summary>Registered in the Portal, and managed there by its owning group.</summary>
/// <param name="RotatedAt">
/// When its secret was last written. This is the one fact about the secret that is safe to show, and a rotation policy
/// is checked against it. Null for a type that holds no secret.
/// </param>
public sealed record PortalOriginModel(DateTimeOffset? RotatedAt) : CredentialOriginModel
{
    public override bool IsEditable => true;
}

/// <summary>Declared in the installation's configuration, whose secret is held there and nowhere else.</summary>
public sealed record InstallationOriginModel : CredentialOriginModel
{
    public override bool IsEditable => false;
}

/// <summary>Whether the credential's issuer accepted it when last asked, as whom, and until when (ADR018).</summary>
/// <param name="AuthenticatedAs">Who the issuer said it is: a login, an ARN or a service account.</param>
/// <param name="ExpiresAt">
/// When its issuer stops accepting it, if the issuer said. Null for a credential that never expires.
/// </param>
public sealed record CredentialIdentityCheckModel(
    VerificationStatus VerificationStatus,
    DateTimeOffset? VerifiedAt,
    string? VerificationMessage,
    string? AuthenticatedAs,
    DateTimeOffset? CheckRequestedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// What a credential's own check presents, and where. Or the answer itself, when the Orchestrator already asked the
/// issuer or could not issue anything. There is one record per case, so a reader is never handed a probe with nothing
/// in it.
/// </summary>
/// <param name="Issuer">Where it is presented: the host, the API, the server, STS.</param>
public abstract record CredentialIdentityProbe(Guid CredentialId, string CredentialName, string CredentialType, string Issuer)
{
    /// <summary>A token or a key, presented as itself — an HTTPS token, an SSH key, a GitLab or Okta token.</summary>
    public static AccessIdentityProbe Presenting(Credential credential, CredentialAccess access) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(), credential.Identity.Issuer, access);

    /// <summary>For an AWS or Kubernetes credential: what a step would be handed, with no target behind it.</summary>
    public static SessionIdentityProbe Presenting(Credential credential, ExecutionTargetSession session) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(), credential.Identity.Issuer, session);

    public static AnsweredIdentityProbe Answered(
        Credential credential, VerificationStatus status, string message, string? authenticatedAs = null) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(), credential.Identity.Issuer,
            status.ToString(), message, authenticatedAs);
}

/// <summary>A credential's own check, to be made by presenting a token or a key to its issuer.</summary>
public sealed record AccessIdentityProbe(
    Guid CredentialId, string CredentialName, string CredentialType, string Issuer, CredentialAccess Access)
    : CredentialIdentityProbe(CredentialId, CredentialName, CredentialType, Issuer);

/// <summary>A credential's own check, to be made with the session a step would be handed.</summary>
public sealed record SessionIdentityProbe(
    Guid CredentialId, string CredentialName, string CredentialType, string Issuer, ExecutionTargetSession Session)
    : CredentialIdentityProbe(CredentialId, CredentialName, CredentialType, Issuer);

/// <summary>
/// A credential's own check that is already answered. The Orchestrator asked the issuer, or could not issue anything.
/// </summary>
/// <param name="Status">A <c>VerificationStatus</c>.</param>
/// <param name="AuthenticatedAs">Who the issuer said the credential is, when it accepted it.</param>
public sealed record AnsweredIdentityProbe(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Issuer,
    string Status,
    string Message,
    string? AuthenticatedAs)
    : CredentialIdentityProbe(CredentialId, CredentialName, CredentialType, Issuer);

/// <summary>How the directory read with this credential last went (ADR010).</summary>
/// <param name="VerifiedAt">When it was last read, whatever that found.</param>
/// <param name="LastReadAt">When it was last read whole — the last good sync.</param>
/// <param name="RosterSize">How many people that read listed.</param>
public sealed record CredentialDirectoryUseModel(
    VerificationStatus VerificationStatus,
    DateTimeOffset? VerifiedAt,
    string? VerificationMessage,
    DateTimeOffset? LastReadAt,
    int? RosterSize,
    DateTimeOffset? CheckRequestedAt);

/// <summary>One type of source a credential opens, where, and whether the last check found it accepted there.</summary>
/// <param name="SourceType">A <c>BlueprintArtifactSourceType</c>: <c>Git</c> or <c>Oci</c>.</param>
public sealed record CredentialSourceAccessModel(
    string SourceType,
    IReadOnlyList<string> UrlPrefixes,
    VerificationStatus VerificationStatus,
    DateTimeOffset? VerifiedAt,
    string? VerificationMessage,
    DateTimeOffset? CheckRequestedAt);

/// <summary>
/// What a use authenticates with, one record per transport. It leaves the Orchestrator only through an audited issue.
/// </summary>
/// <remarks>
/// A record per transport rather than one shape whose set fields show which transport it is. With one shape, a reader
/// guesses SSH because a private key is there, or a mail relay because a URL is there, and so reads a credential by the
/// way it happened to be filled in. Each reader matches the transport it can use.
/// </remarks>
/// <param name="CredentialType">
/// A <c>CredentialType</c>: which issuer it came from, for a reader that asks the issuer something.
/// </param>
/// <param name="Purpose">
/// The <c>CredentialPurpose</c> it was issued for. What the use finds is recorded against this purpose.
/// </param>
public abstract record CredentialAccess(Guid CredentialId, string CredentialName, string CredentialType, string Purpose);

/// <summary>
/// A token presented over HTTPS or to an API: a git host's or a registry's, a GitHub App's installation token minted
/// for this use, a directory's, a Slack app's.
/// </summary>
/// <param name="SourceType">For source access, the type of source it opens.</param>
/// <param name="Username">
/// The HTTPS username, such as <c>x-access-token</c> for a GitHub App. Null where a token is presented alone.
/// </param>
/// <param name="ExpiresAt">When a minted token stops working. Null for a stored one.</param>
public sealed record TokenAccess(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Purpose,
    string Token,
    string? Username = null,
    string? SourceType = null,
    DateTimeOffset? ExpiresAt = null) : CredentialAccess(CredentialId, CredentialName, CredentialType, Purpose);

/// <summary>An SSH key, for a git host reached over SSH.</summary>
/// <param name="User">The SSH user it signs in as — <c>git</c> on most hosts.</param>
/// <param name="PrivateKey">The private key, PEM or OpenSSH format.</param>
/// <param name="HostKeyFingerprint">The host key the server must present, where the credential pins one.</param>
public sealed record SshKeyAccess(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Purpose,
    string User,
    string PrivateKey,
    string? Passphrase = null,
    string? HostKeyFingerprint = null,
    string? SourceType = null) : CredentialAccess(CredentialId, CredentialName, CredentialType, Purpose);

/// <summary>A Teams bot's Bot Connector token, and what every post it makes names (ADR019).</summary>
/// <param name="ConnectorUrl">The Bot Connector a post is sent through.</param>
/// <param name="AppId">The bot's app id, which every post names as who sends it.</param>
/// <param name="TenantId">The tenant it posts in, which every post names too.</param>
public sealed record TeamsBotAccess(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Purpose,
    string Token,
    DateTimeOffset ExpiresAt,
    string ConnectorUrl,
    string AppId,
    string TenantId) : CredentialAccess(CredentialId, CredentialName, CredentialType, Purpose);

/// <summary>The mail relay the platform's mail is sent through, and its login where it asks for one (ADR019).</summary>
/// <param name="Url">The relay's address.</param>
/// <param name="Security">A <c>MailSecurity</c>: how the connection is protected.</param>
/// <param name="Password">Its login's password. Null where the relay asks for no login.</param>
public sealed record MailRelayAccess(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Purpose,
    string Url,
    string Security,
    string? Username = null,
    string? Password = null) : CredentialAccess(CredentialId, CredentialName, CredentialType, Purpose);

/// <summary>What a webhook is signed with (ADR020).</summary>
/// <param name="RetiringKey">
/// For a day after the key was rotated, the key before it. Requests are signed with it too.
/// </param>
public sealed record SigningKeyAccess(
    Guid CredentialId,
    string CredentialName,
    string CredentialType,
    string Purpose,
    string Key,
    string? RetiringKey = null) : CredentialAccess(CredentialId, CredentialName, CredentialType, Purpose);

/// <summary>
/// What checking one use of a credential asks for, with one record per case. The cases are a source and what to
/// present there, a refusal, or the directory. A source's address is chosen here rather than by the caller, so the
/// secret is only ever sent where the credential says it applies. The directory is read as a sync reads it, and
/// nothing is presented for it.
/// </summary>
/// <param name="Purpose">The <c>CredentialPurpose</c> checked.</param>
/// <param name="Address">Where it is checked: a source, or the directory.</param>
public abstract record CredentialCheckRequest(string Purpose, string Address);

/// <summary>Checking a source the credential opens.</summary>
/// <param name="SourceType">The type of source checked.</param>
/// <param name="UrlPrefixes">
/// Every prefix it opens. A host's own API is asked about these prefixes, so a credential is checked whether or not a
/// blueprint fetches from under it yet.
/// </param>
/// <param name="NamedByBlueprint">
/// Whether the address is a source that a blueprint fetches, rather than a prefix. A host may not answer for a prefix
/// that names an organisation.
/// </param>
public abstract record SourceCheckRequest(
    string Purpose, string Address, string SourceType, IReadOnlyList<string> UrlPrefixes, bool NamedByBlueprint)
    : CredentialCheckRequest(Purpose, Address);

/// <summary>A source to check, with what to present there.</summary>
public sealed record IssuedSourceCheck(
    string Purpose, string Address, string SourceType, IReadOnlyList<string> UrlPrefixes, bool NamedByBlueprint,
    CredentialAccess Access) : SourceCheckRequest(Purpose, Address, SourceType, UrlPrefixes, NamedByBlueprint);

/// <summary>
/// A source that the Orchestrator could issue nothing for, such as when an app is not installed for that owner. This is
/// already the check's answer.
/// </summary>
/// <param name="Status">A <c>VerificationStatus</c>.</param>
public sealed record RefusedSourceCheck(
    string Purpose, string Address, string SourceType, IReadOnlyList<string> UrlPrefixes, bool NamedByBlueprint,
    string Status, string Message) : SourceCheckRequest(Purpose, Address, SourceType, UrlPrefixes, NamedByBlueprint);

/// <summary>The directory, read with the credential as a sync reads it: nothing is presented for it.</summary>
public sealed record DirectoryCheck(string Purpose, string Address) : CredentialCheckRequest(Purpose, Address);

/// <summary>
/// The secret parts of a credential, by type: a token or a private key. A token is an HTTPS or API token, an Entra
/// app's client secret, an AWS secret access key, a kubeconfig or a service account's token. A private key is a GitHub
/// App's key, an SSH key and its passphrase, or a client certificate's key. It exists only on its way into the
/// protector and out of it.
/// </summary>
public sealed record CredentialMaterial(
    string? Token = null,
    string? PrivateKey = null,
    string? Passphrase = null)
{
    /// <summary>
    /// The material a type needs, or null for a type that holds no secret. Otherwise it refuses, and names what is
    /// missing or what was given but is not needed.
    /// </summary>
    /// <remarks>
    /// A secret given to a type that holds none is refused rather than dropped. It means somebody filled in the wrong
    /// form. If it were stored, it would be material the platform never uses, kept where it can only be a risk.
    /// </remarks>
    public static CredentialMaterial? For(CredentialIdentity identity, string? secret, string? passphrase)
    {
        if (!identity.HoldsSecret)
        {
            return string.IsNullOrWhiteSpace(secret)
                ? null
                : throw new OrchestratorDomainException(identity is AwsRoleIdentity
                    ? "An AWS role credential holds no secret: the role's trust policy is what lets the platform in."
                    : "An ambient credential holds no secret: it is whatever identity the work happens in.");
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new OrchestratorDomainException(identity switch
            {
                GitHubAppIdentity => "A GitHub App credential needs the app's private key.",
                SshKeyIdentity => "An SSH credential needs a private key.",
                GitLabTokenIdentity => "A GitLab token credential needs the token.",
                OktaTokenIdentity => "An Okta token credential needs the token.",
                EntraAppIdentity => "An Entra app credential needs the application's client secret.",
                AwsAccessKeyIdentity => "An AWS access key credential needs the secret access key.",
                KubeConfigIdentity => "A kubeconfig credential needs the kubeconfig.",
                KubeTokenIdentity => "A Kubernetes token credential needs the service account's token.",
                KubeClientCertificateIdentity => "A Kubernetes client certificate credential needs the certificate's private key.",
                CloudflareApiTokenIdentity => "A Cloudflare API token credential needs the token.",
                AzureServicePrincipalIdentity => "A service principal credential needs its app's client secret.",
                GcpServiceAccountKeyIdentity => "A service account key credential needs the key: the JSON file Google gave when it was made.",
                SlackAppIdentity => "A Slack app credential needs the app's bot token, xoxb-….",
                TeamsBotIdentity => "A Teams bot credential needs its Entra app's client secret.",
                SmtpRelayIdentity relay => $"A mail relay credential with a login needs its password, for {relay.Username}.",
                SigningKeyIdentity => "A signing key credential needs its key.",
                _ => "An HTTPS credential needs a token or password."
            });
        }

        // A key that signs is kept as one — a GitHub App's, an SSH key and its passphrase, a client certificate's;
        // everything else is presented as it is.
        return identity switch
        {
            GitHubAppIdentity or SshKeyIdentity => new CredentialMaterial(
                PrivateKey: secret.Trim(),
                Passphrase: string.IsNullOrEmpty(passphrase) ? null : passphrase),
            KubeClientCertificateIdentity => new CredentialMaterial(PrivateKey: secret.Trim()),
            _ => new CredentialMaterial(Token: secret.Trim())
        };
    }

    /// <summary>Says nothing on purpose, so the material cannot reach a log through string interpolation.</summary>
    public override string ToString() => "[protected]";
}

/// <summary>
/// Encrypts a credential's material on its way in, and reads it back only for an audited issue.
/// </summary>
/// <remarks>
/// The one protector for every credential, including the ones that execution targets name (ADR011). A target holds no
/// material of its own, so there is no second purpose to keep apart from this one.
/// </remarks>
public interface ICredentialProtector
{
    /// <summary>The Data Protection purpose everything here is protected under.</summary>
    /// <remarks>
    /// The name comes from the source credentials that today's credentials were made from. Those credentials kept their
    /// ciphertext, and a new purpose would derive a key that cannot read any of it.
    /// </remarks>
    const string Purpose = "Lembos.Orchestrator.SourceCredential.v1";

    ProtectedSecret Protect(CredentialMaterial material);

    /// <summary>
    /// The one operation that produces plaintext, and the reason the issuing permissions are internal.
    /// </summary>
    CredentialMaterial Unprotect(ProtectedSecret secret);
}

/// <summary>
/// The secret of a credential that the installation declares, as its configuration holds it. It is kept in memory and
/// given only to the broker. It is never written to the database (ADR018).
/// </summary>
public interface IInstallationCredentialSecrets
{
    /// <summary>Its material, or null when the configuration holds none for it any more.</summary>
    CredentialMaterial? MaterialOf(Credential credential);
}

/// <summary>
/// Turns a credential into what one use of it authenticates with — no more than that use needs.
/// </summary>
/// <remarks>
/// The GitHub App case is why this exists: the app's private key never leaves the Orchestrator. Each issue signs a
/// request as the app and finds the app's installation for the address's owner. So one app installed across several
/// organisations needs nothing per organisation. The issue then mints a short-lived token narrowed to the purpose:
/// one repository, read-only, for source access. ADR011 makes the same arrangement for cloud sessions.
/// </remarks>
public interface ICredentialBroker
{
    /// <summary>What fetching <paramref name="address"/> presents.</summary>
    /// <exception cref="CredentialRefusedException">When the host would not issue anything for it.</exception>
    Task<CredentialAccess> IssueForSourceAsync(
        Credential credential,
        BlueprintArtifactSourceType sourceType,
        string address,
        CancellationToken ct = default);

    /// <summary>
    /// What the credential's own check presents to its issuer. For a GitHub App and an Entra app, whose keys never
    /// leave the Orchestrator, it is instead the answer that the Orchestrator got by asking the issuer itself.
    /// </summary>
    /// <exception cref="CredentialRefusedException">When nothing could be issued, saying why.</exception>
    Task<CredentialIdentityProbe> IssueForIdentityCheckAsync(Credential credential, CancellationToken ct = default);

    /// <summary>
    /// What posting the platform's notifications presents: the Slack app's bot token, or a Bot Connector token minted
    /// for the Teams bot, with the app and the tenant that every post names (ADR019).
    /// </summary>
    /// <exception cref="CredentialRefusedException">
    /// When the credential does not post notifications, or Entra refused it.
    /// </exception>
    Task<CredentialAccess> IssueForNotificationsAsync(Credential credential, CancellationToken ct = default);

    /// <summary>
    /// What sending the platform's mail presents: the relay's address and how it is reached, and its login if it asks
    /// for one (ADR019).
    /// </summary>
    /// <exception cref="CredentialRefusedException">
    /// When the credential is not the one that the platform's mail is sent through.
    /// </exception>
    MailRelayAccess IssueForMail(Credential credential);

    /// <summary>
    /// What a group's webhook is signed with: its signing key. For a day after the key was rotated, it also includes
    /// the key before it, which requests are signed with too.
    /// </summary>
    SigningKeyAccess IssueForWebhook(Credential credential);

    /// <summary>What reading the directory presents: a token narrowed to reading its members (ADR010).</summary>
    /// <param name="organization">For a GitHub App, the organisation whose members are read; ignored otherwise.</param>
    /// <exception cref="CredentialRefusedException">When the provider would not issue anything for it.</exception>
    Task<TokenAccess> IssueForDirectoryAsync(
        Credential credential,
        string? organization,
        CancellationToken ct = default);
}

/// <summary>
/// The host refused to issue access for a credential, for example because an app is not installed for that owner or
/// the host rejects a key. It carries the status that a check records it as. Its message reaches a step's failure
/// unchanged.
/// </summary>
public class CredentialRefusedException(VerificationStatus status, string message)
    : OrchestratorDomainException(message)
{
    public VerificationStatus Status { get; } = status;
}

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface ICredentialReadStore
{
    Task<CredentialModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves a credential per target costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, CredentialModel>> GetByIdsAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default);

    /// <param name="owners">When set, only the credentials owned by one of these groups.</param>
    Task<PagedResult<CredentialModel>> ListAsync(
        ListCredentialsQuery query,
        IReadOnlyCollection<Guid>? owners = null,
        CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    /// <param name="owners">When set, only the credentials owned by one of these groups.</param>
    Task<Page<CredentialModel>> ListPageAsync(
        ListCredentialsQuery filter,
        IReadOnlyCollection<Guid>? owners,
        PagingArguments paging,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.InfrastructureCredentialsRead)]
public sealed record GetCredentialByIdQuery(Guid Id) : IQuery<GetCredentialByIdQuery, CredentialModel?>;

internal sealed class GetCredentialByIdQueryHandler(ICredentialReadStore store)
    : IRequestHandler<GetCredentialByIdQuery, ValueTask<CredentialModel?>>
{
    public async ValueTask<CredentialModel?> Handle(GetCredentialByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

/// <param name="Search">Matched against the name and every prefix — "does anything open github.com/acme?".</param>
/// <param name="Type">A <c>CredentialType</c>, to narrow to one type of credential.</param>
/// <param name="Purpose">A <c>CredentialPurpose</c>, to narrow to the credentials that allow it.</param>
/// <param name="Provider">A <c>CredentialProvider</c>, to narrow to the types it groups.</param>
/// <param name="UsableByOwnerId">
/// A group, to narrow to the credentials something it owns may use: those owned by it or an ancestor (ADR011).
/// </param>
[RequiresPermission(PermissionNames.InfrastructureCredentialsRead)]
public sealed record ListCredentialsQuery(
    string? Search = null,
    string? Type = null,
    string? Purpose = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    string? Provider = null,
    Guid? UsableByOwnerId = null)
    : IQuery<ListCredentialsQuery, PagedResult<CredentialModel>>;

internal sealed class ListCredentialsQueryHandler(ICredentialReadStore store, IGroupReader groups)
    : IRequestHandler<ListCredentialsQuery, ValueTask<PagedResult<CredentialModel>>>
{
    public async ValueTask<PagedResult<CredentialModel>> Handle(
        ListCredentialsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(
            request,
            request.UsableByOwnerId is { } ownerId ? await groups.GetAncestorIdsAsync(ownerId, cancellationToken) : null,
            cancellationToken);
}

/// <summary>The credentials of <see cref="ListCredentialsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.InfrastructureCredentialsRead)]
public sealed record ListCredentialsPageQuery(ListCredentialsQuery Filter, PagingArguments Paging)
    : IQuery<ListCredentialsPageQuery, Page<CredentialModel>>;

internal sealed class ListCredentialsPageQueryHandler(ICredentialReadStore store, IGroupReader groups)
    : IRequestHandler<ListCredentialsPageQuery, ValueTask<Page<CredentialModel>>>
{
    public async ValueTask<Page<CredentialModel>> Handle(
        ListCredentialsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(
            request.Filter,
            request.Filter.UsableByOwnerId is { } ownerId
                ? await groups.GetAncestorIdsAsync(ownerId, cancellationToken)
                : null,
            request.Paging,
            cancellationToken);
}
