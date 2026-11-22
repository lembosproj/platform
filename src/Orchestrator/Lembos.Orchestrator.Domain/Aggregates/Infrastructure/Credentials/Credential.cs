using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>How a credential proves who the platform is.</summary>
/// <remarks>Listed by purpose, in the order of <see cref="CredentialPurpose"/>.</remarks>
public enum CredentialType
{
    /// <summary>A username and a token or password over HTTPS, which every git host and registry accepts.</summary>
    HttpsToken = 1,

    /// <summary>A private key, presented over SSH to repositories addressed that way.</summary>
    SshKey = 2,

    /// <summary>
    /// A GitHub App's private key. The key itself is never presented. Each fetch is given a short-lived installation
    /// token for the one repository, minted for the organisation that the repository belongs to.
    /// </summary>
    GitHubApp = 3,

    /// <summary>A GitLab personal, group or project access token, presented to its instance's API.</summary>
    GitLabToken = 4,

    /// <summary>
    /// A Microsoft Entra application's client secret. The secret itself is never presented, as with a GitHub App's key.
    /// Each use is given a short-lived Graph token that the Orchestrator obtains for the application.
    /// </summary>
    EntraApp = 5,

    /// <summary>An Okta API token, presented to its organisation's API.</summary>
    OktaToken = 6,

    // ── How targets are reached (ADR011) ──

    /// <summary>An AWS access key: its id, and its secret access key. Handed to a tool step as itself.</summary>
    AwsAccessKey = 7,

    /// <summary>
    /// An AWS role: the role's ARN and the external id its trust policy asks for. The Orchestrator assumes it with its
    /// own identity for each session. It holds no secret, because the trust policy is what lets the platform in.
    /// </summary>
    AwsRole = 8,

    /// <summary>
    /// The identity of the process a tool step runs in, such as an instance profile or IRSA. It holds no secret and no
    /// identity: it is whatever the worker's own default credential chain finds.
    /// </summary>
    AwsAmbient = 9,

    /// <summary>
    /// An Entra app's service principal and its client secret, which Azure roles are assigned to. Handed to a tool step
    /// as itself, since the Azure provider takes no token in its place.
    /// </summary>
    AzureServicePrincipal = 10,

    /// <summary>
    /// A managed identity the worker runs with: one attached to it and named by its client id, or the worker's own. It
    /// holds no secret, because Azure issues its tokens to the worker itself.
    /// </summary>
    AzureAmbient = 11,

    /// <summary>
    /// A Google service account and its key, the JSON file Google gives once. The key is never handed to a tool step.
    /// The Orchestrator exchanges it for an access token, and the run is given that token.
    /// </summary>
    GcpServiceAccountKey = 12,

    /// <summary>
    /// A Google service account the Orchestrator impersonates from its own Google identity. It holds no secret: Google
    /// issues the account's tokens to the Orchestrator, as when an AWS role is assumed.
    /// </summary>
    GcpImpersonation = 13,

    /// <summary>
    /// The Google identity the worker runs as, such as a Compute Engine or GKE service account. It holds no secret,
    /// because Google issues its tokens to the worker itself.
    /// </summary>
    GcpAmbient = 14,

    /// <summary>A kubeconfig, whole.</summary>
    KubeConfig = 15,

    /// <summary>A Kubernetes service account's bearer token.</summary>
    KubeToken = 16,

    /// <summary>A client certificate, and the private key that goes with it.</summary>
    KubeClientCertificate = 17,

    /// <summary>A Cloudflare API token, owned by an account or by a user. Handed to a tool step as itself.</summary>
    CloudflareApiToken = 18,

    // ── How the platform tells people things (ADR019) ──

    /// <summary>A Slack app's bot token, which posts the platform's notifications in its workspace.</summary>
    SlackApp = 19,

    /// <summary>
    /// A Teams bot's Entra app and its client secret. The bot posts the platform's notifications in its tenant's Teams.
    /// The secret is never presented: each post is given a Bot Connector token the Orchestrator obtains for the app.
    /// </summary>
    TeamsBot = 20,

    /// <summary>
    /// A mail relay, reached over SMTP, and its login when it asks for one. It is never handed to a person. The
    /// platform sends all its mail through it, both notifications and account mail (ADR019).
    /// </summary>
    SmtpRelay = 21,

    /// <summary>
    /// A key the platform generates to sign what it sends one webhook endpoint (Standard Webhooks), shown to its owner
    /// once. Owned by the group whose endpoint it is.
    /// </summary>
    SigningKey = 22
}

/// <summary>
/// Whose system a credential proves the platform to. Lists are grouped by it, and a type is chosen under it.
/// </summary>
/// <remarks>Derived from the type, never stored, so grouping differently later moves no row.</remarks>
public enum CredentialProvider
{
    /// <summary>Any git host or registry, by HTTPS or SSH.</summary>
    Git = 1,

    GitHub = 2,
    GitLab = 3,

    Microsoft = 4,

    Okta = 5,
    Aws = 6,

    Google = 7,

    Kubernetes = 8,
    Cloudflare = 9,
    Slack = 10,

    /// <summary>Whoever runs the mail relay: a provider's, or the organisation's own.</summary>
    Mail = 11,

    /// <summary>A group's own endpoint. The platform signs what it sends there.</summary>
    Webhook = 12
}

/// <summary>What a credential may be used for. A use is given only a credential that allows it (ADR018).</summary>
public enum CredentialPurpose
{
    /// <summary>Fetching blueprint artifacts from the git repositories and registries under its prefixes.</summary>
    SourceAccess = 1,

    /// <summary>Reading the directory the platform's people are provisioned from (ADR010).</summary>
    Directory = 2,

    /// <summary>Authenticating to the execution targets that name it, in their account or cluster (ADR011).</summary>
    ExecutionTarget = 3,

    /// <summary>Posting the platform's notifications to the people and channels that asked for them (ADR019).</summary>
    Notifications = 4,

    /// <summary>
    /// Sending the platform's mail through its relay: notifications, connection codes and account mail (ADR019).
    /// </summary>
    Mail = 5,

    /// <summary>Signing what the platform sends a group's webhook (ADR020).</summary>
    Webhook = 6
}

/// <summary>
/// How the platform proves who it is to something outside it: a token, a GitHub App's key, an SSH key — and nothing
/// about where it is presented.
/// </summary>
/// <remarks>It says what it may be used for, so only the owner of the secret decides where it goes (ADR018).</remarks>
public abstract class Credential : OwnedEntity<Principal, Group>, IAggregateRoot, IHasQualifiedName
{
    /// <summary>The namespace of a declared credential whose declaration names none: the platform team's.</summary>
    public const string DefaultDeclaredNamespace = "platform";

    private readonly List<CredentialSourceAccess> _sourceAccess = [];

    public QualifiedName Name { get; private set; } = null!;
    public string? Description { get; private set; }

    public CredentialType Type { get; private set; }

    /// <summary>
    /// Who the platform says it is (a username, an app's id, a role's ARN), and the rules that its type decides. It is
    /// not secret, so it is shown.
    /// </summary>
    public abstract CredentialIdentity Identity { get; }

    /// <summary>
    /// Where it is declared, which decides who changes it. For one registered in the Portal, it also holds the secret.
    /// It is built from <see cref="IsDeclared"/> and the secret's columns, which are what is stored.
    /// </summary>
    public CredentialOrigin Origin => IsDeclared ? new InstallationOrigin() : new PortalOrigin(StoredSecret);

    /// <summary>
    /// Whether the installation's configuration declares it. This is its origin, in the form that a query asks.
    /// </summary>
    public bool IsDeclared { get; private set; }

    /// <summary>A Portal credential's secret, which <see cref="Origin"/> holds; never set for a declared one.</summary>
    private protected ProtectedSecret? StoredSecret { get; set; }

    /// <summary>The sources it opens, one entry per type of source.</summary>
    public IReadOnlyList<CredentialSourceAccess> SourceAccess => _sourceAccess.AsReadOnly();

    /// <summary>Whether it reads the platform's directory, and how the last read went; null when it does not.</summary>
    public CredentialDirectoryUse? Directory { get; private set; }

    /// <summary>
    /// Whether the platform's notifications go out through it, as the installation says. A Slack app or a Teams bot
    /// posts them, and a relay offers them as email.
    /// </summary>
    /// <remarks>
    /// A flag, not a use with its own verification as the directory has. Posting proves nothing that the credential's
    /// own check has not, and a post that fails is recorded on the delivery it failed for.
    /// </remarks>
    public bool Notifies { get; private set; }

    /// <summary>Whether the platform's mail is sent through it, as the installation says.</summary>
    /// <remarks>A flag for the same reason as <see cref="Notifies"/>: a message that fails is recorded.</remarks>
    public bool SendsMail { get; private set; }

    public CredentialIdentityCheck IdentityCheck { get; private set; } = null!;

    /// <summary>
    /// The person whose change or request made the latest ask for its checks, so the check is made as theirs. Null
    /// where the platform asked.
    /// </summary>
    public Guid? CheckRequestedById { get; private set; }

    /// <summary>What it may be used for, worked out from what it says and from its type (ADR018).</summary>
    public IReadOnlyList<CredentialPurpose> Purposes =>
    [
        .. _sourceAccess.Count > 0 ? [CredentialPurpose.SourceAccess] : Array.Empty<CredentialPurpose>(),
        .. Directory is not null ? [CredentialPurpose.Directory] : Array.Empty<CredentialPurpose>(),
        .. TargetMethod is not null ? [CredentialPurpose.ExecutionTarget] : Array.Empty<CredentialPurpose>(),
        .. Notifies ? [CredentialPurpose.Notifications] : Array.Empty<CredentialPurpose>(),
        .. SendsMail ? [CredentialPurpose.Mail] : Array.Empty<CredentialPurpose>(),
        .. this is SigningKeyCredential ? [CredentialPurpose.Webhook] : Array.Empty<CredentialPurpose>()
    ];

    public CredentialProvider Provider => Identity.Provider;

    /// <inheritdoc cref="CredentialIdentity.TargetMethod"/>
    public CredentialMethod? TargetMethod => Identity.TargetMethod;

    public bool Allows(CredentialPurpose purpose) => Purposes.Contains(purpose);

    // EF Core
    protected Credential() { }

    private protected Credential(Basics basics, CredentialIdentity identity)
        : base(basics.OwnerId, basics.CreatedById)
    {
        if (basics.Name is null)
            throw new OrchestratorDomainException("Credential name is required.");

        Id = basics.Id;
        Name = basics.Name;
        Type = identity.Type;
        Description = basics.Description;
        IdentityCheck = new CredentialIdentityCheck(Guid.CreateVersion7());
    }

    /// <summary>What every credential starts with, whichever its type and origin.</summary>
    internal sealed record Basics(Guid Id, QualifiedName Name, Guid OwnerId, string? Description, Guid? CreatedById);

    // ── Registered or declared ──

    /// <summary>A credential somebody registers in the Portal, of the type of <paramref name="identity"/>.</summary>
    /// <param name="secret">What it proves its identity with; null for a type that holds no secret.</param>
    public static Credential Register(
        QualifiedName name,
        CredentialIdentity identity,
        ProtectedSecret? secret,
        Guid ownerId,
        string? description,
        Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(identity);
        EnsureSecretFits(identity, secret);

        var credential = Create(new Basics(Guid.CreateVersion7(), name, ownerId, description, createdById), identity);
        credential.StoredSecret = secret;

        credential.RaiseDomainEvent(new CredentialRegisteredDomainEvent(
            credential.Id, name.ToString(), credential.Type.ToString()));
        credential.AskForCheck();

        return credential;
    }

    /// <summary>A credential that the installation's configuration declares under <paramref name="key"/>.</summary>
    /// <remarks>
    /// Its id is <see cref="DeclaredId"/> of the key and not of the namespace, so every start finds the same row, with
    /// its audit trail and checks.
    /// </remarks>
    public static Credential Declare(
        string key,
        QualifiedName name,
        CredentialIdentity identity,
        Guid ownerId,
        string? description,
        Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(identity);

        var credential = Create(new Basics(DeclaredId(key), name, ownerId, description, createdById), identity);
        credential.IsDeclared = true;

        credential.RaiseDomainEvent(new CredentialDeclaredDomainEvent(
            credential.Id, name.ToString(), credential.Type.ToString()));
        credential.AskForCheck();

        return credential;
    }

    private static Credential Create(Basics basics, CredentialIdentity identity) => identity switch
    {
        HttpsTokenIdentity https => new HttpsTokenCredential(basics, https),
        GitHubAppIdentity app => new GitHubAppCredential(basics, app),
        SshKeyIdentity ssh => new SshKeyCredential(basics, ssh),
        GitLabTokenIdentity gitlab => new GitLabTokenCredential(basics, gitlab),
        EntraAppIdentity entra => new EntraAppCredential(basics, entra),
        AwsAccessKeyIdentity key => new AwsAccessKeyCredential(basics, key),
        AwsRoleIdentity role => new AwsRoleCredential(basics, role),
        AwsAmbientIdentity ambient => new AwsAmbientCredential(basics, ambient),
        KubeConfigIdentity => new KubeConfigCredential(basics),
        KubeTokenIdentity token => new KubeTokenCredential(basics, token),
        KubeClientCertificateIdentity certificate => new KubeClientCertificateCredential(basics, certificate),
        CloudflareApiTokenIdentity cloudflare => new CloudflareApiTokenCredential(basics, cloudflare),
        AzureServicePrincipalIdentity principal => new AzureServicePrincipalCredential(basics, principal),
        AzureAmbientIdentity ambient => new AzureAmbientCredential(basics, ambient),
        GcpServiceAccountKeyIdentity key => new GcpServiceAccountKeyCredential(basics, key),
        GcpImpersonationIdentity impersonation => new GcpImpersonationCredential(basics, impersonation),
        GcpAmbientIdentity ambient => new GcpAmbientCredential(basics, ambient),
        OktaTokenIdentity okta => new OktaTokenCredential(basics, okta),
        SlackAppIdentity => new SlackAppCredential(basics),
        SmtpRelayIdentity relay => new SmtpRelayCredential(basics, relay),
        SigningKeyIdentity => new SigningKeyCredential(basics),
        TeamsBotIdentity bot => new TeamsBotCredential(basics, bot),
        _ => throw new OrchestratorDomainException($"Invalid credential type '{identity.Type}'.")
    };

    /// <summary>The id that a credential the installation declares under <paramref name="key"/> always has.</summary>
    public static Guid DeclaredId(string key)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"lembos:installation-credential:{key.ToLowerInvariant()}"));

        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    public EntityRef ToRef() => EntityRef.To(InfrastructureEntityTypes.Credential, Id);

    /// <inheritdoc cref="CredentialIdentity.CanFetch"/>
    public bool CanFetch(BlueprintArtifactSourceType sourceType) => Identity.CanFetch(sourceType);

    /// <inheritdoc cref="CredentialIdentity.CanReadDirectory"/>
    public bool CanReadDirectory => Identity.CanReadDirectory;

    public CredentialSourceAccess? SourceAccessFor(BlueprintArtifactSourceType sourceType) =>
        _sourceAccess.FirstOrDefault(access => access.SourceType == sourceType);

    // ── Matching ──

    /// <summary>
    /// The length of this credential's most specific prefix covering <paramref name="source"/>, or null when none does.
    /// </summary>
    public int? MatchLength(BlueprintArtifactSource source) =>
        SourceAccessFor(source.Type)?.MatchLength(source);

    /// <summary>
    /// The credential to fetch a source with, by longest covering prefix; null to fetch it anonymously.
    /// </summary>
    public static Credential? MostSpecificFor(IEnumerable<Credential> credentials, BlueprintArtifactSource source) =>
        credentials
            .Select(credential => (Credential: credential, Length: credential.MatchLength(source)))
            .Where(match => match.Length is not null)
            .OrderByDescending(match => match.Length)
            .Select(match => match.Credential)
            .FirstOrDefault();

    /// <summary>Where to present this credential to check one type of source it opens (ADR018).</summary>
    /// <remarks>
    /// A real source where there is one, because a prefix is often an organisation, and a git server does not answer
    /// for an organisation's URL. A source that a more specific credential covers proves nothing about this one.
    /// </remarks>
    /// <param name="candidates">Sources on this credential's hosts, newest first.</param>
    /// <param name="credentials">Every credential opening this type of source, this one included.</param>
    public (string Address, bool NamedByBlueprint) AddressToCheck(
        BlueprintArtifactSourceType sourceType,
        IEnumerable<BlueprintArtifactSource> candidates,
        IReadOnlyCollection<Credential> credentials)
    {
        var access = SourceAccessFor(sourceType)
            ?? throw new OrchestratorDomainException($"'{Name}' opens no {sourceType} sources.");

        return candidates.FirstOrDefault(aSource => MostSpecificFor(credentials, aSource)?.Id == Id) is { } source
            ? (SourceAddress.Normalize(source.Address), true)
            : (access.UrlPrefixes[0], false);
    }

    // ── Mutations ──

    /// <summary>Refuses a change to a credential the installation declares, which the next start would undo.</summary>
    public void EnsureManagedHere()
    {
        if (IsDeclared)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is declared by the installation. Change it in the platform's configuration, under "
                + $"platform:integrations:credentials:{Name.Name}.");
        }
    }

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        EnsureManagedHere();

        if (newName is null)
            throw new OrchestratorDomainException("Credential name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new CredentialRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        EnsureManagedHere();

        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>Replaces who the platform authenticates as and the secret it proves it with.</summary>
    /// <remarks>
    /// Both at once, because a token is issued to a user and a key belongs to an app. Replacing one without the other
    /// could pair a name with somebody else's secret.
    /// </remarks>
    public void Rotate(CredentialIdentity identity, ProtectedSecret? secret, Guid? modifiedByUserId)
    {
        EnsureManagedHere();
        ArgumentNullException.ThrowIfNull(identity);

        // A key typed in would be one the platform did not generate and its webhook's page never showed, and replacing
        // it here would drop the overlap its receiver changes over in.
        if (this is SigningKeyCredential)
            throw new OrchestratorDomainException($"'{Name}' is a webhook's signing key, which Lembos generates. Rotate it as one, which shows the new key once.");

        if (identity.Type != Type)
            throw new OrchestratorDomainException($"'{Name}' is {Article.Before(Type)} credential, and stays one: rotating it keeps its type.");

        // As fixed as the type: the targets naming it were checked against the cloud it was issued in (ADR011).
        if (identity.CloudName != Identity.CloudName)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' was issued in {Identity.CloudName}, and stays there: one issued in {identity.CloudName} is a "
                + "different credential. Register it as one.");
        }

        EnsureSecretFits(identity, secret);

        Reidentify(identity);
        StoredSecret = secret;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new CredentialRotatedDomainEvent(Id, Name.ToString()));

        IdentityCheck.Invalidate();

        foreach (var access in _sourceAccess)
            access.Invalidate();

        Directory?.Invalidate();

        AskForCheck();
    }

    private void ApplyDirectoryUse(bool directory, Guid? modifiedByUserId)
    {
        if (directory == Directory is not null)
            return;

        if (directory && !CanReadDirectory)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)} credential, which cannot read a directory. GitHub reads with a GitHubApp, Entra "
                + "with an EntraApp, GitLab with a GitLabToken, Okta with an OktaToken.");
        }

        Directory = directory ? new CredentialDirectoryUse(DateTimeOffset.UtcNow) : null;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialDirectoryUseChangedDomainEvent(Id, Name.ToString(), directory));
    }

    private void ApplyNotificationsUse(bool notifies, Guid? modifiedByUserId)
    {
        if (notifies == Notifies)
            return;

        if (notifies && !Identity.CanNotify)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)} credential, which cannot send notifications. Slack's are posted with a SlackApp, "
                + "Teams' with a TeamsBot, email's sent through an SmtpRelay.");
        }

        Notifies = notifies;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialNotificationsUseChangedDomainEvent(Id, Name.ToString(), notifies));
    }

    private void ApplyMailUse(bool sendsMail, Guid? modifiedByUserId)
    {
        if (sendsMail == SendsMail)
            return;

        if (sendsMail && !Identity.CanSendMail)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)} credential, which cannot send mail. The platform's mail is sent with an SmtpRelay.");
        }

        SendsMail = sendsMail;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialMailUseChangedDomainEvent(Id, Name.ToString(), sendsMail));
    }

    /// <summary>Sets where it opens one type of source. Given no prefixes, it stops opening that type.</summary>
    /// <remarks>
    /// Separate from <see cref="Rotate"/>, so that replacing what is presented can never silently start sending it
    /// somewhere else.
    /// </remarks>
    public void ReplaceSourceAccess(
        BlueprintArtifactSourceType sourceType,
        IEnumerable<string> urlPrefixes,
        Guid? modifiedByUserId)
    {
        EnsureManagedHere();
        ApplySourceAccess(sourceType, urlPrefixes, modifiedByUserId);
    }

    private void ApplySourceAccess(
        BlueprintArtifactSourceType sourceType,
        IEnumerable<string> urlPrefixes,
        Guid? modifiedByUserId)
    {
        if (!Enum.IsDefined(sourceType))
            throw new OrchestratorDomainException($"Invalid source type '{sourceType}'.");

        var prefixes = CredentialSourceAccess.NormalizePrefixes(sourceType, Type, urlPrefixes);
        var existing = SourceAccessFor(sourceType);

        if (prefixes.Count > 0 && !CanFetch(sourceType))
        {
            throw new OrchestratorDomainException(TargetMethod is not null
                ? $"'{Name}' is {Article.Before(Type)} credential, which reaches execution targets and opens no source."
                : $"'{Name}' is {Article.Before(Type)} credential, which opens git repositories. An OCI registry takes a username and a "
                  + "token.");
        }

        var previous = existing?.UrlPrefixes.ToList() ?? [];

        if (prefixes.Count == 0)
        {
            if (existing is null)
                return;

            _sourceAccess.Remove(existing);
        }
        else if (existing is null)
        {
            existing = new CredentialSourceAccess(sourceType, prefixes);
            _sourceAccess.Add(existing);
        }
        else if (!existing.ReplacePrefixes(prefixes))
        {
            return;
        }
        else
        {
            // Accepted for one set of repositories says nothing about another.
            existing.Invalidate();
        }

        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialSourceAccessChangedDomainEvent(
            Id, Name.ToString(), sourceType.ToString(), previous, prefixes));

        if (prefixes.Count > 0)
            AskForCheck();
    }

    /// <summary>Whether an issuer answers when it is presented. A webhook's signing key has none to ask.</summary>
    public virtual bool CanBeChecked => true;

    /// <summary>Asks for the credential to be presented again to its issuer and wherever it is used.</summary>
    public void RequestCheck(Guid? modifiedByUserId)
    {
        if (!CanBeChecked)
            throw new OrchestratorDomainException(
                $"'{Name}' is a webhook's signing key, which nobody issued to ask. Send its webhook a test event instead.");

        Touch(modifiedByUserId);
        AskForCheck();
    }

    /// <summary>Records what its issuer answered: accepted, as whom and until when, or why not.</summary>
    /// <param name="checkId">The group execution of the check that found it; null where no check recorded it.</param>
    /// <param name="expiresAt">When the issuer stops accepting it, where the issuer says.</param>
    public void RecordIdentityVerification(
        VerificationStatus status,
        string? message,
        string? authenticatedAs,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo = null,
        Guid? checkId = null,
        DateTimeOffset? expiresAt = null)
    {
        if (!Enum.IsDefined(status))
            throw new OrchestratorDomainException($"Invalid verification status '{status}'.");

        if (IdentityCheck.Record(status, message, authenticatedAs, expiresAt, checkedAt, askedUpTo))
        {
            RaiseDomainEvent(new CredentialVerificationChangedDomainEvent(
                Id, Name.ToString(), CredentialVerificationChangedDomainEvent.OwnCheck, Scope: null, status.ToString(),
                message, checkId));
        }
    }

    /// <remarks>Dropped for a type of source it no longer opens: nobody uses those prefixes any more.</remarks>
    /// <param name="checkId">The group execution of the check that found it; null where no check recorded it.</param>
    public void RecordSourceAccessVerification(
        BlueprintArtifactSourceType sourceType,
        VerificationStatus status,
        string? message,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo = null,
        Guid? checkId = null)
    {
        if (!Enum.IsDefined(status))
            throw new OrchestratorDomainException($"Invalid verification status '{status}'.");

        if (SourceAccessFor(sourceType) is not { } access)
            return;

        if (access.RecordVerification(status, message, checkedAt, askedUpTo))
        {
            RaiseDomainEvent(new CredentialVerificationChangedDomainEvent(
                Id, Name.ToString(), CredentialPurpose.SourceAccess.ToString(), sourceType.ToString(),
                status.ToString(), message, checkId));
        }
    }

    /// <summary>Records what a sync or a check found in the directory, and how many people it listed.</summary>
    /// <remarks>Dropped for a credential that no longer reads the directory: nobody makes that use any more.</remarks>
    /// <param name="checkId">The group execution of the check that found it; null where no check recorded it.</param>
    public void RecordDirectoryVerification(
        VerificationStatus status,
        string? message,
        int? rosterSize,
        DateTimeOffset readAt,
        DateTimeOffset? askedUpTo = null,
        Guid? checkId = null)
    {
        if (!Enum.IsDefined(status))
            throw new OrchestratorDomainException($"Invalid verification status '{status}'.");

        if (Directory is not { } use)
            return;

        if (use.Record(status, message, rosterSize, readAt, askedUpTo))
        {
            RaiseDomainEvent(new CredentialVerificationChangedDomainEvent(
                Id, Name.ToString(), CredentialPurpose.Directory.ToString(), Scope: null, status.ToString(), message,
                checkId));
        }
    }

    /// <summary>
    /// Closes each ask that a check made at <paramref name="upTo"/> was for, once the check ended, whether it was
    /// answered or a step could not ask. An ask made since then stays open, and the next check is made from it.
    /// </summary>
    /// <remarks>
    /// An ask the ended check could not answer is not asked again by itself; a person retries it (ADR018).
    /// </remarks>
    public void CloseCheckRequests(DateTimeOffset upTo)
    {
        var closed = IdentityCheck.CloseCheckRequest(upTo);
        closed |= Directory?.CloseCheckRequest(upTo) ?? false;

        foreach (var access in _sourceAccess)
            closed |= access.CloseCheckRequest(upTo);

        if (!closed)
            return;

        Touch(null);
        RaiseDomainEvent(new CredentialCheckRequestClosedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>Records that this credential is being removed. The caller removes the row and its uses.</summary>
    public void Remove(Guid? modifiedByUserId)
    {
        EnsureManagedHere();
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialRemovedDomainEvent(Id, Name.ToString()));
    }

    // ── Declared by the installation ──

    /// <summary>
    /// Brings a credential the installation declares into line with its configuration, and asks for it to be checked.
    /// </summary>
    /// <remarks>Of its own type only. Checked on every start, because the secret cannot be compared (ADR018).</remarks>
    public void Reconcile(
        QualifiedName name,
        CredentialIdentity identity,
        Guid ownerId,
        string? description,
        IReadOnlyDictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> sourceAccess,
        bool directory,
        bool notifications,
        bool mail,
        Guid? modifiedByUserId)
    {
        if (!IsDeclared)
            throw new OrchestratorDomainException($"'{Name}' is registered in the Portal, not declared by the installation.");
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(identity);

        if (identity.Type != Type)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)} credential. One declared as {identity.Type} replaces it, as a credential of its own.");
        }

        if (name != Name)
        {
            var oldName = Name;
            Name = name;
            Touch(modifiedByUserId);
            RaiseDomainEvent(new CredentialRenamedDomainEvent(Id, oldName.ToString(), name.ToString()));
        }

        var before = (Identity, Description, OwnerId);

        Reidentify(identity);
        Description = description;

        if (OwnerId != ownerId)
            ChangeOwner(ownerId, modifiedByUserId);

        if (before != (Identity, Description, OwnerId))
        {
            Touch(modifiedByUserId);
            RaiseDomainEvent(new CredentialDeclarationChangedDomainEvent(Id, Name.ToString()));
        }

        foreach (var sourceType in Enum.GetValues<BlueprintArtifactSourceType>())
        {
            ApplySourceAccess(
                sourceType,
                sourceAccess.TryGetValue(sourceType, out var prefixes) ? prefixes : [],
                modifiedByUserId);
        }

        ApplyDirectoryUse(directory, modifiedByUserId);
        ApplyNotificationsUse(notifications, modifiedByUserId);
        ApplyMailUse(mail, modifiedByUserId);

        IdentityCheck.Invalidate();

        foreach (var access in _sourceAccess)
            access.Invalidate();

        Directory?.Invalidate();

        AskForCheck();
    }

    /// <summary>
    /// Stops opening <paramref name="prefixes"/> because <paramref name="declared"/>, a credential the installation
    /// declares, opens them now.
    /// </summary>
    /// <remarks>
    /// The installation's declaration wins a clash because it is the platform's own configuration. Otherwise a Portal
    /// credential registered before it would leave it opening nothing, with nothing on the page to say why.
    /// </remarks>
    public void YieldTo(
        Credential declared,
        BlueprintArtifactSourceType sourceType,
        IReadOnlyCollection<string> prefixes,
        Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(declared);

        if (IsDeclared || !declared.IsDeclared)
            throw new OrchestratorDomainException("Only a Portal credential yields a prefix, and only to a declared one.");

        if (SourceAccessFor(sourceType) is not { } access)
            return;

        var yielded = access.UrlPrefixes.Where(prefix => prefixes.Contains(prefix, StringComparer.OrdinalIgnoreCase)).ToList();

        if (yielded.Count == 0)
            return;

        RaiseDomainEvent(new CredentialPrefixesYieldedDomainEvent(
            Id, Name.ToString(), sourceType.ToString(), yielded, declared.Name.ToString()));

        ApplySourceAccess(sourceType, access.UrlPrefixes.Except(yielded, StringComparer.OrdinalIgnoreCase).ToList(), modifiedByUserId);
    }

    /// <summary>Records that the installation no longer declares this credential. The caller removes the row.</summary>
    public void Undeclare(Guid? modifiedByUserId)
    {
        if (!IsDeclared)
            throw new OrchestratorDomainException($"'{Name}' is registered in the Portal, not declared by the installation.");

        Touch(modifiedByUserId);
        RaiseDomainEvent(new CredentialRemovedDomainEvent(Id, Name.ToString()));
    }

    /// <remarks>One request per change, however many parts of the change ask for a check.</remarks>
    private void AskForCheck()
    {
        if (!CanBeChecked)
            return;

        // Every ask follows the change that made it, which stamped who made it.
        CheckRequestedById = LastModifiedById ?? CreatedById;

        var now = DateTimeOffset.UtcNow;
        IdentityCheck.AskForCheck(now);

        foreach (var access in _sourceAccess)
            access.AskForCheck(now);

        Directory?.AskForCheck(now);

        if (DomainEvents?.OfType<CredentialCheckRequestedDomainEvent>().Any() != true)
            RaiseDomainEvent(new CredentialCheckRequestedDomainEvent(Id, Name.ToString()));
    }

    // ── What each type needs ──

    private static void EnsureSecretFits(CredentialIdentity identity, ProtectedSecret? secret)
    {
        if (identity.HoldsSecret && secret is null)
            throw new OrchestratorDomainException($"{Article.CapitalBefore(identity.Type)} credential needs its secret.");
        if (!identity.HoldsSecret && secret is not null)
            throw new OrchestratorDomainException($"{Article.CapitalBefore(identity.Type)} credential holds no secret: nothing it proves itself with is one.");
    }

    /// <summary>Takes <paramref name="identity"/>, of this credential's own type, as who it authenticates as.</summary>
    private protected abstract void Reidentify(CredentialIdentity identity);
}
