using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// Who a credential authenticates as, without its secret, and what its type may be used for. One record per
/// <see cref="CredentialType"/>, with only the fields that type reads (ADR018).
/// </summary>
/// <remarks>
/// It stays a value that a rotation replaces whole, because a token issued to one user is never half moved to another.
/// </remarks>
public abstract record CredentialIdentity
{
    private protected CredentialIdentity() { }

    public abstract CredentialType Type { get; }

    public abstract CredentialProvider Provider { get; }

    public virtual bool HoldsSecret => HoldsSecretFor(Type);

    /// <summary>How a target that names it is authenticated to. Null for a type that no target uses (ADR011).</summary>
    public CredentialMethod? TargetMethod => TargetMethodFor(Type);

    /// <summary>
    /// Whether the Orchestrator, which holds it, runs its own check, rather than a worker that is handed it the way a
    /// target hands it over. The Orchestrator always checks a type that no target uses.
    /// </summary>
    public virtual bool IsCheckedByTheOrchestrator => TargetMethod is null;

    /// <summary>
    /// Which of its vendor's separate clouds it was issued in, as the vendor writes it, such as an AWS partition. Null
    /// for a type whose vendor has one cloud. A target names only a credential of its own cloud (ADR011).
    /// </summary>
    public virtual string? CloudName => null;

    /// <summary>Whether it can open a type of source at all.</summary>
    public virtual bool CanFetch(BlueprintArtifactSourceType sourceType) => false;

    /// <summary>Whether it can read a directory at all (ADR010).</summary>
    public virtual bool CanReadDirectory => false;

    /// <summary>Whether it can post the platform's notifications (ADR019).</summary>
    public virtual bool CanNotify => false;

    /// <summary>Whether the platform's mail can be sent with it (ADR019).</summary>
    public virtual bool CanSendMail => false;

    /// <summary>
    /// Where it was issued, and so where its own check presents it, as checks and audit rows show it.
    /// </summary>
    public abstract string Issuer { get; }

    /// <summary>
    /// Builds the identity of <paramref name="type"/> from flat fields, as the API and the installation's configuration
    /// give them. Fields that another type reads are ignored. A field that this type needs and lacks is refused by
    /// name.
    /// </summary>
    /// <param name="url">
    /// Where an HTTPS token, a GitLab token (gitlab.com when none) or an Okta token was issued, or a mail relay's
    /// address.
    /// </param>
    /// <param name="emulatorUrl">
    /// For an AWS, Azure service principal or Google credential, an emulator used in place of the vendor. Its check
    /// asks
    /// the emulator.
    /// </param>
    /// <param name="cloud">
    /// For an AWS credential, the partition it was issued in, <c>aws</c> when empty. For a Google credential, its
    /// universe.
    /// </param>
    /// <param name="appId">
    /// An app's id: a GitHub App's, a Teams bot's, or the client id of an Entra app, a service principal or a managed
    /// identity.
    /// </param>
    public static CredentialIdentity For(
        CredentialType type,
        string? username = null,
        string? appId = null,
        string? apiUrl = null,
        string? hostKeyFingerprint = null,
        string? tenantId = null,
        string? roleArn = null,
        string? externalId = null,
        string? clientCertificate = null,
        string? url = null,
        string? host = null,
        string? emulatorUrl = null,
        string? serverUrl = null,
        string? certificateAuthority = null,
        string? security = null,
        string? cloud = null,
        string? accountId = null,
        string? serviceAccount = null) => type switch
        {
            CredentialType.HttpsToken => new HttpsTokenIdentity(username, url),
            CredentialType.GitHubApp => new GitHubAppIdentity(appId, apiUrl),
            CredentialType.SshKey => new SshKeyIdentity(username, host, hostKeyFingerprint),
            CredentialType.GitLabToken => new GitLabTokenIdentity(url),
            CredentialType.OktaToken => new OktaTokenIdentity(url),
            CredentialType.EntraApp => new EntraAppIdentity(tenantId, appId),
            CredentialType.AwsAccessKey => new AwsAccessKeyIdentity(username, AwsPartitionOf(cloud), emulatorUrl),
            CredentialType.AwsRole => new AwsRoleIdentity(roleArn, externalId, emulatorUrl).Claiming(cloud),
            CredentialType.AwsAmbient => new AwsAmbientIdentity(AwsPartitionOf(cloud), emulatorUrl),
            CredentialType.KubeConfig => new KubeConfigIdentity(),
            CredentialType.KubeToken => new KubeTokenIdentity(serverUrl, certificateAuthority),
            CredentialType.KubeClientCertificate =>
                new KubeClientCertificateIdentity(clientCertificate, serverUrl, certificateAuthority),
            CredentialType.CloudflareApiToken => new CloudflareApiTokenIdentity(accountId),
            CredentialType.AzureServicePrincipal => new AzureServicePrincipalIdentity(tenantId, appId, emulatorUrl),
            CredentialType.AzureAmbient => new AzureAmbientIdentity(appId, tenantId),
            CredentialType.GcpServiceAccountKey => new GcpServiceAccountKeyIdentity(serviceAccount, cloud, emulatorUrl),
            CredentialType.GcpImpersonation => new GcpImpersonationIdentity(serviceAccount, cloud, emulatorUrl),
            CredentialType.GcpAmbient => new GcpAmbientIdentity(cloud),
            CredentialType.SlackApp => new SlackAppIdentity(),
            CredentialType.TeamsBot => new TeamsBotIdentity(appId, tenantId),
            CredentialType.SmtpRelay => new SmtpRelayIdentity(url, MailSecurityOf(security), username),
            CredentialType.SigningKey => new SigningKeyIdentity(),
            _ => throw new OrchestratorDomainException($"Invalid credential type '{type}'.")
        };

    /// <summary>
    /// How a target that names a credential of <paramref name="type"/> is authenticated to. It is defined per type, so
    /// the credentials that a target type takes are known before any credential exists.
    /// </summary>
    public static CredentialMethod? TargetMethodFor(CredentialType type) => type switch
    {
        CredentialType.AwsAccessKey => CredentialMethod.AwsStaticKeys,
        CredentialType.AwsRole => CredentialMethod.AwsAssumeRole,
        CredentialType.AwsAmbient => CredentialMethod.AwsAmbient,
        CredentialType.KubeConfig => CredentialMethod.KubeConfig,
        CredentialType.KubeToken => CredentialMethod.KubeServiceAccountToken,
        CredentialType.KubeClientCertificate => CredentialMethod.KubeClientCertificate,
        CredentialType.CloudflareApiToken => CredentialMethod.CloudflareApiToken,
        CredentialType.AzureServicePrincipal => CredentialMethod.AzureServicePrincipal,
        CredentialType.AzureAmbient => CredentialMethod.AzureAmbient,
        CredentialType.GcpServiceAccountKey => CredentialMethod.GcpServiceAccountKey,
        CredentialType.GcpImpersonation => CredentialMethod.GcpImpersonation,
        CredentialType.GcpAmbient => CredentialMethod.GcpAmbient,
        _ => null
    };

    /// <summary>
    /// Whether a credential of <paramref name="type"/> holds a secret. It is defined per type, so an installation's own
    /// credentials are checked against the same rule before any credential exists.
    /// </summary>
    /// <param name="signsIn">For a mail relay, whether it has a login. Every other type ignores it.</param>
    public static bool HoldsSecretFor(CredentialType type, bool signsIn = true) => type switch
    {
        CredentialType.AwsRole or CredentialType.AwsAmbient or CredentialType.AzureAmbient
            or CredentialType.GcpImpersonation or CredentialType.GcpAmbient => false,
        CredentialType.SmtpRelay => signsIn,
        _ => true
    };

    protected static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>An AWS partition from flat text. Empty means the commercial partition.</summary>
    protected static AwsPartition AwsPartitionOf(string? cloud) =>
        string.IsNullOrWhiteSpace(cloud)
            ? AwsPartition.Aws
            : AwsPartitions.TryParse(cloud, out var partition)
                ? partition
                : throw new OrchestratorDomainException(
                    $"'{cloud}' is not an AWS partition. Expected one of: {AwsPartitions.Accepted}.");

    /// <summary>How a mail relay's hop is protected, from flat text. Empty means STARTTLS.</summary>
    private static MailSecurity MailSecurityOf(string? security) =>
        Normalize(security) is not { } mode
            ? MailSecurity.StartTls
            : Enum.TryParse<MailSecurity>(mode, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw new OrchestratorDomainException(
                    $"A mail relay's security is '{mode}'. Expected one of: {string.Join(", ", Enum.GetNames<MailSecurity>())}.");

    /// <summary>An app's or a managed identity's client id: a GUID, as Azure writes it.</summary>
    protected static string ClientIdOf(string value) =>
        Guid.TryParse(value, out var id)
            ? id.ToString()
            : throw new OrchestratorDomainException(
                $"'{value}' is not a client id. One is a GUID, as the app's or the identity's Overview page shows it.");

    /// <summary>A Google service account's email, lower-cased, as its key file or the console writes it.</summary>
    protected static string ServiceAccountOf(string value)
    {
        var at = value.IndexOf('@', StringComparison.Ordinal);

        return at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.')
               && !value.Any(char.IsWhiteSpace)
            ? value.ToLowerInvariant()
            : throw new OrchestratorDomainException(
                $"'{value}' is not a service account's email, such as deploy@acme-prod.iam.gserviceaccount.com.");
    }

    protected static string Required(string? value, string message) =>
        Normalize(value) ?? throw new OrchestratorDomainException(message);

    /// <summary>An absolute http or https URL, without a trailing slash.</summary>
    protected static string WebUrl(string url, string example, bool httpsOnly = false) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (!httpsOnly && uri.Scheme == Uri.UriSchemeHttp))
            ? uri.ToString().TrimEnd('/')
            : throw new OrchestratorDomainException(
                $"'{url}' is not an {(httpsOnly ? "https" : "http or https")} URL. One is written {example}.");

    protected static string? OptionalWebUrl(string? url, string example) =>
        Normalize(url) is { } given ? WebUrl(given, example) : null;
}

// ── Sources and directories ──

/// <summary>A username and a token or password, presented over HTTPS. Every git host and registry takes one.</summary>
public sealed record HttpsTokenIdentity : CredentialIdentity
{
    public HttpsTokenIdentity(string? username, string? url)
    {
        Username = Required(username,
            "An HTTPS credential needs a username. Hosts that authenticate by token alone accept any non-empty "
            + "one — GitHub takes x-access-token, GitLab oauth2.");
        Url = WebUrl(Required(url,
            "An HTTPS credential needs the host that issued it — https://github.com, https://gitlab.acme.com, "
            + "https://ghcr.io — where it is checked."), "https://github.com");
    }

    public string Username { get; }

    /// <summary>The host that issued it — a git host, or a registry.</summary>
    public string Url { get; }

    public override string Issuer => Url;

    public override CredentialType Type => CredentialType.HttpsToken;
    public override CredentialProvider Provider => CredentialProvider.Git;

    /// <remarks>Both an OCI registry and a git host over HTTPS take a username and a token.</remarks>
    public override bool CanFetch(BlueprintArtifactSourceType sourceType) => true;
}

/// <summary>A private key presented over SSH, with the host key its server must present (ADR018).</summary>
public sealed record SshKeyIdentity : CredentialIdentity
{
    public SshKeyIdentity(string? user, string? host, string? hostKeyFingerprint)
    {
        User = Normalize(user) ?? "git";
        Host = ValidateHost(Required(host,
            "An SSH credential needs the host it authenticates to — github.com, or git.acme.com:2222 — where it is "
            + "checked, against the host key it pins."));
        HostKeyFingerprint = ValidateFingerprint(Required(hostKeyFingerprint,
            "An SSH credential needs the host key fingerprint of the server it reaches, as SHA256:…, so a server "
            + "presenting any other key is refused. `ssh-keyscan host | ssh-keygen -lf -` prints it."));
    }

    /// <summary>The SSH user — <c>git</c> on GitHub, GitLab and Bitbucket, and when none is given.</summary>
    public string User { get; }

    /// <summary>The host it authenticates to, with its port when not 22.</summary>
    public string Host { get; }

    /// <summary>The SSH host key the server must present, as its <c>SHA256:</c> fingerprint.</summary>
    public string HostKeyFingerprint { get; }

    public override string Issuer => Host;

    public override CredentialType Type => CredentialType.SshKey;
    public override CredentialProvider Provider => CredentialProvider.Git;

    public override bool CanFetch(BlueprintArtifactSourceType sourceType) => sourceType == BlueprintArtifactSourceType.Git;

    private static string ValidateHost(string host)
    {
        var (name, port) = host.LastIndexOf(':') is var colon and > 0 ? (host[..colon], host[(colon + 1)..]) : (host, null);

        return Uri.CheckHostName(name) != UriHostNameType.Unknown && name.IndexOfAny(['/', '@', ' ']) < 0
               && (port is null || int.TryParse(port, out var number) && number is > 0 and < 65536)
            ? host
            : throw new OrchestratorDomainException(
                $"'{host}' is not an SSH host. One is written github.com, or git.acme.com:2222 with its port.");
    }

    private static string ValidateFingerprint(string fingerprint) =>
        fingerprint.StartsWith("SHA256:", StringComparison.Ordinal)
            ? fingerprint
            : throw new OrchestratorDomainException(
                $"'{fingerprint}' is not a SHA256 host key fingerprint. `ssh-keyscan host | ssh-keygen -lf -` prints "
                + "one, starting SHA256:.");
}

/// <summary>
/// A GitHub App. Its private key is never presented. Each use is given a short-lived installation token, minted for the
/// organisation it is used in.
/// </summary>
public sealed record GitHubAppIdentity : CredentialIdentity
{
    public const string GitHubApiUrl = "https://api.github.com";

    public GitHubAppIdentity(string? appId, string? apiUrl = null)
    {
        AppId = Required(appId, "A GitHub App credential needs the app's id.");
        ApiUrl = Normalize(apiUrl) is { } api ? ValidateApiUrl(api) : GitHubApiUrl;
    }

    /// <summary>The app's id. It is public, and its signed requests are issued as it.</summary>
    public string AppId { get; }

    /// <summary>Where the app's API is: github.com's, unless this is GitHub Enterprise Server.</summary>
    public string ApiUrl { get; }

    public override string Issuer => ApiUrl;

    public override CredentialType Type => CredentialType.GitHubApp;
    public override CredentialProvider Provider => CredentialProvider.GitHub;

    public override bool CanFetch(BlueprintArtifactSourceType sourceType) => sourceType == BlueprintArtifactSourceType.Git;
    public override bool CanReadDirectory => true;

    private static string ValidateApiUrl(string apiUrl) =>
        Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.ToString().TrimEnd('/')
            : throw new OrchestratorDomainException(
                $"'{apiUrl}' is not an https URL. A GitHub Enterprise Server API is written https://ghe.acme.com/api/v3.");
}

/// <summary>
/// A GitLab access token, presented to its instance's API as <c>PRIVATE-TOKEN</c>. It reads a directory. A git source
/// is opened with an <see cref="HttpsTokenIdentity"/> instead, which says the username that a fetch presents.
/// </summary>
public sealed record GitLabTokenIdentity : CredentialIdentity
{
    public const string GitLabUrl = "https://gitlab.com";

    public GitLabTokenIdentity(string? url = null) =>
        Url = Normalize(url) is { } given ? WebUrl(given, "https://gitlab.acme.com") : GitLabUrl;

    public string Url { get; }

    public override string Issuer => Url;
    public override CredentialType Type => CredentialType.GitLabToken;
    public override CredentialProvider Provider => CredentialProvider.GitLab;
    public override bool CanReadDirectory => true;
}

/// <summary>An Okta API token, presented to its organisation's API as <c>SSWS</c>. It reads a directory.</summary>
public sealed record OktaTokenIdentity : CredentialIdentity
{
    public OktaTokenIdentity(string? url) =>
        Url = WebUrl(Required(url, "An Okta token credential needs its organisation — https://acme.okta.com."),
            "https://acme.okta.com", httpsOnly: true);

    public string Url { get; }

    public override string Issuer => Url;
    public override CredentialType Type => CredentialType.OktaToken;
    public override CredentialProvider Provider => CredentialProvider.Okta;
    public override bool CanReadDirectory => true;
}

/// <summary>
/// A Microsoft Entra application. Its client secret is never presented. Each use is given a short-lived Graph token
/// that the Orchestrator obtains for the application.
/// </summary>
public sealed record EntraAppIdentity : CredentialIdentity
{
    /// <summary>
    /// Where Entra issues tokens in the public cloud, where every commercial tenant signs in (ADR018).
    /// </summary>
    public const string SignInUrl = "https://login.microsoftonline.com";

    public EntraAppIdentity(string? tenantId, string? clientId)
    {
        TenantId = Required(tenantId, "An Entra app credential needs the tenant id it belongs to.");
        ClientId = Required(clientId, "An Entra app credential needs the application's client id.");
    }

    /// <summary>The tenant the application belongs to. It is public, and its tokens are asked for there.</summary>
    public string TenantId { get; }

    public string ClientId { get; }

    /// <summary>The tenant's own token endpoint lives under this.</summary>
    public string Authority => $"{SignInUrl}/{Uri.EscapeDataString(TenantId)}";

    public override string Issuer => Authority;

    public override CredentialType Type => CredentialType.EntraApp;
    public override CredentialProvider Provider => CredentialProvider.Microsoft;
    public override bool CanReadDirectory => true;
}

// ── Execution targets (ADR011) ──
//
// An AWS credential is checked by STS, which every principal may ask who it is whatever its policies, inside the
// partition it was issued in. EmulatorUrl is for an emulator alone, which STS is then asked at; a real account has
// none, and is asked at its partition's own.

/// <summary>
/// An AWS access key. Its id is here and its secret access key is the secret. A tool step is handed the key itself.
/// </summary>
public sealed record AwsAccessKeyIdentity : CredentialIdentity
{
    public AwsAccessKeyIdentity(
        string? accessKeyId,
        AwsPartition partition = AwsPartition.Aws,
        string? emulatorUrl = null)
    {
        AccessKeyId = Required(accessKeyId, "An AWS access key credential needs the access key id.");
        Partition = partition;
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "https://localstack.acme.test:4566");
    }

    public string AccessKeyId { get; }

    public AwsPartition Partition { get; }

    public string? EmulatorUrl { get; }

    public override string Issuer => EmulatorUrl ?? Partition.StsUrl();

    public override string CloudName => Partition.Token();

    public override CredentialType Type => CredentialType.AwsAccessKey;
    public override CredentialProvider Provider => CredentialProvider.Aws;
}

/// <summary>
/// An AWS role, assumed with the Orchestrator's own identity for each session. It has no secret: the role's trust
/// policy is what lets the platform in.
/// </summary>
public sealed record AwsRoleIdentity : CredentialIdentity
{
    public AwsRoleIdentity(string? roleArn, string? externalId = null, string? emulatorUrl = null)
    {
        RoleArn = ValidateRoleArn(Required(roleArn, "An AWS role credential needs the ARN of the role it assumes."));
        Partition = PartitionOf(RoleArn);
        ExternalId = Normalize(externalId);
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "https://localstack.acme.test:4566");
    }

    /// <summary>This role, refused when <paramref name="partition"/> names a partition other than its ARN's.</summary>
    /// <param name="partition">The partition the role is in, when given separately. The ARN's partition
    /// decides.</param>
    internal AwsRoleIdentity Claiming(string? partition) =>
        string.IsNullOrWhiteSpace(partition) || AwsPartitionOf(partition) == Partition
            ? this
            : throw new OrchestratorDomainException(
                $"'{RoleArn}' is a role in {Partition.Token()}, not {partition}. The ARN's partition is the role's.");

    public string RoleArn { get; }

    /// <summary>The partition its ARN names: <c>arn:aws-us-gov:iam::…</c> is a GovCloud role.</summary>
    public AwsPartition Partition { get; }

    /// <summary>
    /// The external id that the role's trust policy asks for, to tell this platform apart from any other that the role
    /// trusts. AWS says it is not a secret, so it is shown.
    /// </summary>
    public string? ExternalId { get; }

    public string? EmulatorUrl { get; }

    public override string Issuer => EmulatorUrl ?? Partition.StsUrl();

    public override string CloudName => Partition.Token();

    public override CredentialType Type => CredentialType.AwsRole;
    public override CredentialProvider Provider => CredentialProvider.Aws;

    private static string ValidateRoleArn(string roleArn) =>
        roleArn.StartsWith("arn:", StringComparison.Ordinal) && roleArn.Contains(":role/", StringComparison.Ordinal)
            ? roleArn
            : throw new OrchestratorDomainException(
                $"'{roleArn}' is not a role ARN. One is written arn:aws:iam::123456789012:role/deployer.");

    private static AwsPartition PartitionOf(string roleArn)
    {
        var token = roleArn.Split(':')[1];

        return AwsPartitions.TryParse(token, out var partition) && token == partition.Token()
            ? partition
            : throw new OrchestratorDomainException(
                $"'{roleArn}' names partition '{token}'. Expected one of: {AwsPartitions.Accepted}.");
    }
}

/// <summary>
/// The identity of the process that a tool step runs in, such as an instance profile or IRSA. It holds nothing. It is
/// whatever the worker's own default chain finds, in the partition the worker runs in.
/// </summary>
public sealed record AwsAmbientIdentity : CredentialIdentity
{
    public AwsAmbientIdentity(AwsPartition partition = AwsPartition.Aws, string? emulatorUrl = null)
    {
        Partition = partition;
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "https://localstack.acme.test:4566");
    }

    public AwsPartition Partition { get; }

    public string? EmulatorUrl { get; }

    public override string Issuer => EmulatorUrl ?? Partition.StsUrl();

    public override string CloudName => Partition.Token();

    public override CredentialType Type => CredentialType.AwsAmbient;
    public override CredentialProvider Provider => CredentialProvider.Aws;
}

/// <summary>A whole kubeconfig as the secret. It carries the cluster's address and trust with it.</summary>
public sealed record KubeConfigIdentity : CredentialIdentity
{
    public override string Issuer => "the cluster its kubeconfig names";

    public override CredentialType Type => CredentialType.KubeConfig;
    public override CredentialProvider Provider => CredentialProvider.Kubernetes;
}

/// <summary>
/// The API server a Kubernetes token or client certificate was issued by. Its own check presents it there, and a target
/// that names it reaches this server when the target names no server of its own.
/// </summary>
/// <param name="CertificateAuthority">
/// Its CA, base64 PEM. Without one, the server's certificate is verified against the public CAs, never skipped.
/// </param>
public sealed record KubeCluster(string ServerUrl, string? CertificateAuthority)
{
    internal static KubeCluster From(string? serverUrl, string? certificateAuthority, string credential) =>
        new(Uri.TryCreate(Normalize(serverUrl) ?? throw new OrchestratorDomainException(
                    $"{Article.CapitalBefore(credential)} credential needs the API server that issued it — https://k8s.acme.com:6443."),
                UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                ? uri.ToString().TrimEnd('/')
                : throw new OrchestratorDomainException(
                    $"'{serverUrl}' is not an https URL. A cluster's API server is written https://k8s.acme.com:6443."),
            Normalize(certificateAuthority));

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A Kubernetes service account's bearer token, as the secret, and the cluster that issued it.</summary>
public sealed record KubeTokenIdentity : CredentialIdentity
{
    public KubeTokenIdentity(string? serverUrl, string? certificateAuthority = null) =>
        (ServerUrl, CertificateAuthority) = KubeCluster.From(serverUrl, certificateAuthority, "Kubernetes token");

    public KubeCluster Cluster => new(ServerUrl, CertificateAuthority);

    public string ServerUrl { get; }

    public string? CertificateAuthority { get; }

    public override string Issuer => ServerUrl;

    public override CredentialType Type => CredentialType.KubeToken;
    public override CredentialProvider Provider => CredentialProvider.Kubernetes;
}

/// <summary>
/// A Kubernetes client certificate and the cluster that issued it. The certificate's private key is the secret.
/// </summary>
public sealed record KubeClientCertificateIdentity : CredentialIdentity
{
    public KubeClientCertificateIdentity(string? certificate, string? serverUrl, string? certificateAuthority = null)
    {
        Certificate = Required(certificate, "A Kubernetes client certificate credential needs the certificate, PEM.");

        if (!Certificate.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            throw new OrchestratorDomainException("The client certificate is not PEM: it starts -----BEGIN CERTIFICATE-----.");

        (ServerUrl, CertificateAuthority) =
            KubeCluster.From(serverUrl, certificateAuthority, "Kubernetes client certificate");
    }

    public string Certificate { get; }

    public KubeCluster Cluster => new(ServerUrl, CertificateAuthority);

    public string ServerUrl { get; }

    public string? CertificateAuthority { get; }

    public override string Issuer => ServerUrl;

    public override CredentialType Type => CredentialType.KubeClientCertificate;
    public override CredentialProvider Provider => CredentialProvider.Kubernetes;
}

/// <summary>
/// A Cloudflare API token, owned by the account it names or, when it names none, by a user. A tool step is handed the
/// token itself, because Cloudflare issues nothing shorter-lived from it.
/// </summary>
/// <remarks>
/// An account's token is verified at that account, and a user's at the user's own endpoint. Neither endpoint answers
/// for the other, so the credential names the account instead of trying both.
/// </remarks>
public sealed record CloudflareApiTokenIdentity : CredentialIdentity
{
    public const string ApiUrl = "https://api.cloudflare.com/client/v4";

    public CloudflareApiTokenIdentity(string? accountId = null) =>
        AccountId = Normalize(accountId) is { } given ? CloudflareAccounts.Id(given) : null;

    /// <summary>The account that owns the token. Null for a token that a user owns.</summary>
    public string? AccountId { get; }

    public override string Issuer => AccountId is null ? $"{ApiUrl}/user" : $"{ApiUrl}/accounts/{AccountId}";

    public override CredentialType Type => CredentialType.CloudflareApiToken;
    public override CredentialProvider Provider => CredentialProvider.Cloudflare;
}

/// <summary>
/// An Entra app's service principal and its client secret. Azure roles are assigned to it, and a subscription is signed
/// in to as it. It has the same shape as an <see cref="EntraAppIdentity"/> or a Teams bot, but is a type of its own so
/// that the rights each is given stay apart.
/// </summary>
/// <remarks>A run is still handed the secret, because the Azure provider takes no token in its place.</remarks>
public sealed record AzureServicePrincipalIdentity : CredentialIdentity
{
    public AzureServicePrincipalIdentity(string? tenantId, string? clientId, string? emulatorUrl = null)
    {
        TenantId = Required(tenantId,
            "A service principal credential needs the tenant its app is in — its id, or a domain such as "
            + "contoso.onmicrosoft.com.");
        ClientId = ClientIdOf(Required(clientId,
            "A service principal credential needs its app's client id, as the app's Overview page shows it."));
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "https://floci-az.acme.test:4578");
    }

    public string TenantId { get; }

    public string ClientId { get; }

    /// <summary>
    /// An emulator used in place of Entra and Azure, where its token is asked for. Null for Azure itself.
    /// </summary>
    public string? EmulatorUrl { get; }

    /// <summary>The tenant's own token endpoint lives under this.</summary>
    public string Authority => $"{EmulatorUrl ?? EntraAppIdentity.SignInUrl}/{Uri.EscapeDataString(TenantId)}";

    public override string Issuer => Authority;

    public override bool IsCheckedByTheOrchestrator => true;

    public override CredentialType Type => CredentialType.AzureServicePrincipal;
    public override CredentialProvider Provider => CredentialProvider.Microsoft;
}

/// <summary>
/// A managed identity that the worker runs with: one attached to it, named by its client id, or the worker's own when
/// none is named. It has no secret, because Azure issues its tokens to the worker itself, wherever it runs in Azure.
/// </summary>
/// <remarks>
/// A worker may carry several identities, and naming one keeps each target to its own rights. Any work on that worker
/// could still ask for the others, so only a separate worker pool keeps two trust boundaries apart.
/// </remarks>
public sealed record AzureAmbientIdentity : CredentialIdentity
{
    public const string ManagedIdentityEndpoint = "http://169.254.169.254/metadata/identity";

    public AzureAmbientIdentity(string? clientId = null, string? tenantId = null)
    {
        ClientId = Normalize(clientId) is { } given ? ClientIdOf(given) : null;
        TenantId = Normalize(tenantId);
    }

    /// <summary>The attached identity's client id. Null for the worker's own, system-assigned identity.</summary>
    public string? ClientId { get; }

    /// <summary>The tenant the identity is in, when given. Otherwise the worker's environment provides it.</summary>
    public string? TenantId { get; }

    public override string Issuer => ManagedIdentityEndpoint;

    public override CredentialType Type => CredentialType.AzureAmbient;
    public override CredentialProvider Provider => CredentialProvider.Microsoft;
}

/// <summary>
/// A Google service account and its key, the JSON file that Google gives only once. A project's roles are granted to
/// the account, and the project is reached as it.
/// </summary>
public sealed record GcpServiceAccountKeyIdentity : CredentialIdentity
{
    public GcpServiceAccountKeyIdentity(string? serviceAccount, string? universeDomain = null, string? emulatorUrl = null)
    {
        ServiceAccount = ServiceAccountOf(Required(serviceAccount,
            "A service account key credential needs the service account it is for: its email, the key file's client_email."));
        UniverseDomain = GcpUniverse.Of(universeDomain);
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "http://floci-gcp.acme.test:4588");
    }

    /// <summary>The identity a key file names: the account it is for, in the universe it was issued in.</summary>
    public static GcpServiceAccountKeyIdentity For(GcpServiceAccountKey key, string? emulatorUrl = null) =>
        new(key.ServiceAccount, key.UniverseDomain, emulatorUrl);

    public string ServiceAccount { get; }

    public string UniverseDomain { get; }

    /// <summary>An emulator used in place of Google, where the key is exchanged. Null for Google itself.</summary>
    public string? EmulatorUrl { get; }

    public string TokenUrl => EmulatorUrl is { } emulator
        ? $"{emulator.TrimEnd('/')}/oauth2/v4/token"
        : $"https://oauth2.{UniverseDomain}/token";

    public override string Issuer => TokenUrl;

    public override string CloudName => UniverseDomain;

    public override bool IsCheckedByTheOrchestrator => true;

    public override CredentialType Type => CredentialType.GcpServiceAccountKey;
    public override CredentialProvider Provider => CredentialProvider.Google;
}

/// <summary>
/// A Google service account that the Orchestrator impersonates from its own Google identity. That identity is the
/// Compute Engine or GKE service account it runs as, or the default credentials its environment names. It has no
/// secret: Google issues the Orchestrator the account's tokens, the way an AWS role is assumed.
/// </summary>
/// <remarks>The trust lives with the account's owner, so there is nothing to rotate here (ADR011).</remarks>
public sealed record GcpImpersonationIdentity : CredentialIdentity
{
    public GcpImpersonationIdentity(string? serviceAccount, string? universeDomain = null, string? emulatorUrl = null)
    {
        ServiceAccount = ServiceAccountOf(Required(serviceAccount,
            "An impersonation credential needs the service account to impersonate: its email."));
        UniverseDomain = GcpUniverse.Of(universeDomain);
        EmulatorUrl = OptionalWebUrl(emulatorUrl, "http://floci-gcp.acme.test:4588");
    }

    public string ServiceAccount { get; }

    public string UniverseDomain { get; }

    /// <summary>
    /// An emulator used in place of Google, where the account's token is asked for. Null for Google itself.
    /// </summary>
    public string? EmulatorUrl { get; }

    public string CredentialsUrl => EmulatorUrl?.TrimEnd('/') ?? $"https://iamcredentials.{UniverseDomain}";

    public override string Issuer => CredentialsUrl;

    public override string CloudName => UniverseDomain;

    public override bool IsCheckedByTheOrchestrator => true;

    public override CredentialType Type => CredentialType.GcpImpersonation;
    public override CredentialProvider Provider => CredentialProvider.Google;
}

/// <summary>
/// The Google identity the worker runs as: the Compute Engine or GKE service account that its machine or pod is given,
/// found the standard way. It has no secret, because Google issues its tokens to the worker itself.
/// </summary>
/// <remarks>
/// Every target that names it can reach what that one identity can, so only a separate worker pool keeps two trust
/// boundaries apart.
/// </remarks>
public sealed record GcpAmbientIdentity : CredentialIdentity
{
    public const string MetadataServer = "http://metadata.google.internal";

    public GcpAmbientIdentity(string? universeDomain = null) => UniverseDomain = GcpUniverse.Of(universeDomain);

    public string UniverseDomain { get; }

    public override string Issuer => MetadataServer;

    public override string CloudName => UniverseDomain;

    public override CredentialType Type => CredentialType.GcpAmbient;
    public override CredentialProvider Provider => CredentialProvider.Google;
}

// ── How the platform tells people things ──

/// <summary>
/// A Slack app's bot token. It does not name its workspace: the token belongs to one workspace, and Slack's
/// <c>auth.test</c> says which.
/// </summary>
public sealed record SlackAppIdentity : CredentialIdentity
{
    /// <summary>Where Slack's Web API answers, for every workspace a commercial app is installed in.</summary>
    public const string ApiUrl = "https://slack.com/api";

    public override string Issuer => ApiUrl;
    public override CredentialType Type => CredentialType.SlackApp;
    public override CredentialProvider Provider => CredentialProvider.Slack;
    public override bool CanNotify => true;
}

/// <summary>
/// A Teams bot: its Entra app and the tenant that app belongs to. The app's client secret is the secret, and it is
/// never presented. Each post is given a Bot Connector token that the Orchestrator obtains for the app, as it does an
/// Entra app's Graph token (ADR018).
/// </summary>
/// <remarks>
/// Both ids are GUIDs, kept in lower case as Entra writes them. A channel's link names its tenant that way, and the bot
/// can never post in a link from a tenant other than its own.
/// </remarks>
public sealed record TeamsBotIdentity : CredentialIdentity
{
    /// <summary>
    /// Where the Bot Connector takes a message that the bot sends before anyone writes to it, for every commercial
    /// tenant (ADR018).
    /// </summary>
    public const string ServiceUrl = "https://smba.trafficmanager.net/teams/";

    public TeamsBotIdentity(string? appId, string? tenantId)
    {
        AppId = Id(
            Required(appId, "A Teams bot credential needs the bot's app id — its Entra app's client id."),
            "the bot's app id: Entra writes it as a GUID, on the app's Overview as Application (client) ID");
        TenantId = Id(
            Required(tenantId, "A Teams bot credential needs the tenant its Entra app belongs to."),
            "a tenant id: Entra writes it as a GUID, on the app's Overview as Directory (tenant) ID");
    }

    /// <summary>
    /// The bot's id in Teams, which is its Entra app's client id. It is public, and every post is sent as it.
    /// </summary>
    public string AppId { get; }

    /// <summary>The tenant the app belongs to, where its tokens are asked for and the only one it posts in.</summary>
    public string TenantId { get; }

    /// <summary>The tenant's own token endpoint lives under this.</summary>
    public string Authority => $"{EntraAppIdentity.SignInUrl}/{TenantId}";

    public override string Issuer => Authority;
    public override CredentialType Type => CredentialType.TeamsBot;

    /// <remarks>It proves the platform to Entra, which issues its tokens. Teams is only where it posts.</remarks>
    public override CredentialProvider Provider => CredentialProvider.Microsoft;

    public override bool CanNotify => true;

    private static string Id(string value, string what) =>
        Guid.TryParse(value, out var id)
            ? id.ToString()
            : throw new OrchestratorDomainException($"'{value}' is not {what}.");
}

/// <summary>
/// A mail relay: where it is, how the hop to it is protected, and the login it asks for, if any. The login's password
/// is the secret.
/// </summary>
/// <remarks>
/// A login over an unencrypted hop is refused. SMTP AUTH sends the password as base64, which anyone can read, and with
/// it somebody else could send through the relay as this platform.
/// </remarks>
public sealed record SmtpRelayIdentity : CredentialIdentity
{
    public SmtpRelayIdentity(string? url, MailSecurity security = MailSecurity.StartTls, string? username = null)
    {
        var given = Required(url,
            "A mail relay needs where it is: smtp://host:port, or smtps://host:port for TLS from the first byte.");

        if (!Uri.TryCreate(given, UriKind.Absolute, out var uri) || uri.Scheme is not ("smtp" or "smtps")
            || string.IsNullOrEmpty(uri.Host))
        {
            throw new OrchestratorDomainException(
                $"'{given}' is not a mail relay's address. One is written smtp://mail.acme.com:587, or smtps:// for TLS "
                + "from the first byte.");
        }

        Url = uri.IsDefaultPort || uri.Port < 0 ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port}";

        // smtps:// is TLS from the first byte whatever is said beside it, because that is what the scheme means.
        if (!Enum.IsDefined(security))
            throw new OrchestratorDomainException($"Invalid mail security '{security}'.");

        Security = uri.Scheme == "smtps" ? MailSecurity.Tls : security;

        Username = Normalize(username);

        if (Username is not null && Security == MailSecurity.None)
        {
            throw new OrchestratorDomainException(
                "A mail relay with a login is reached encrypted: over None its password would cross the network in "
                + "clear. Use StartTls, or Tls with an smtps:// address.");
        }
    }

    /// <summary><c>smtp://host:port</c>, or <c>smtps://</c> for TLS from the first byte.</summary>
    public string Url { get; }

    public MailSecurity Security { get; }

    /// <summary>The relay's login. Null for a relay that asks for none.</summary>
    public string? Username { get; }

    public override string Issuer => Url;
    public override CredentialType Type => CredentialType.SmtpRelay;
    public override CredentialProvider Provider => CredentialProvider.Mail;
    public override bool HoldsSecret => HoldsSecretFor(Type, signsIn: Username is not null);
    public override bool CanSendMail => true;

    /// <remarks>
    /// It sends notifications as email, the same way as the platform's mail, once the installation marks it for that.
    /// </remarks>
    public override bool CanNotify => true;
}

/// <summary>
/// A key that the platform signs one webhook's events with (Standard Webhooks). Only the platform issued it, so there
/// is nobody to ask about it. The endpoint accepting its signed test event is what proves it (ADR020).
/// </summary>
public sealed record SigningKeyIdentity : CredentialIdentity
{
    public override string Issuer => "Lembos";
    public override CredentialType Type => CredentialType.SigningKey;
    public override CredentialProvider Provider => CredentialProvider.Webhook;
}
