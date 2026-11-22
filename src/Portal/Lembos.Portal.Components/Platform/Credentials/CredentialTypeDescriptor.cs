using Lembos.Components.Icons;
using Lembos.Portal.Components.Platform.Credentials.Dialogs;

namespace Lembos.Portal.Components.Platform.Credentials;

/// <summary>
/// What the Portal shows and asks for one type of credential, found by the type that a credential is read with. For a
/// type that the Portal registers, it also holds the draft its sheets edit and the component that edits it.
/// </summary>
/// <param name="Label">The type under its provider — "Role", where its provider is AWS.</param>
/// <param name="FullLabel">The type where its provider is not shown beside it — "AWS role".</param>
internal sealed record CredentialTypeDescriptor(string Type, string Provider, string Label, string FullLabel)
{
    /// <summary>
    /// Whether it proves anything with a secret. A role is let in by its trust policy, and the ambient identity is the
    /// process's own.
    /// </summary>
    public bool HoldsSecret => NoSecret is null;

    /// <summary>The text shown in place of the secret, for a type that holds none.</summary>
    public string? NoSecret { get; init; }

    /// <summary>
    /// The types of source it can open. A registry takes a token, and only a git host takes the other types.
    /// </summary>
    public IReadOnlyList<string> SourceTypes { get; init; } = [];

    /// <summary>Whether it can fetch sources at all — an API token and an Entra app read a directory only.</summary>
    public bool CanFetch => SourceTypes.Count > 0;

    /// <summary>A git prefix it opens, as it is written — an HTTPS URL, or an SSH address for a key.</summary>
    public string GitPrefix { get; init; } = "https://github.com/acme";

    /// <summary>How its git prefixes are written, shown where they are typed.</summary>
    public string GitPrefixHelp { get; init; } = "HTTPS URLs — https://github.com/acme covers acme/infra, not acme-labs/infra.";

    /// <summary>
    /// Whether execution targets authenticate with it. A target names the credential it uses, rather than matching it
    /// by prefix.
    /// </summary>
    public bool IsForTargets { get; init; }

    /// <summary>
    /// Where it posts the platform's notifications, for a chat app that the installation names (ADR019). Null for a
    /// type that posts nothing.
    /// </summary>
    public string? PostsWhere { get; init; }

    public bool PostsInChat => PostsWhere is not null;

    /// <summary>
    /// Whether its webhook owns it. A signing key is made with a webhook, rotated through it and removed with it, so
    /// the server refuses rotating or removing it here (ADR020). Rotating through the webhook shows the new key once
    /// and keeps the old key signing for a day.
    /// </summary>
    public bool IsWebhookKey { get; init; }

    /// <summary>What rotating it is called among its actions; null where it is not rotated on its own page.</summary>
    public string? RotateLabel { get; init; }

    /// <summary>The draft a sheet edits for a new one; null for a type the Portal does not register.</summary>
    public Func<CredentialDraft>? NewDraft { get; init; }

    /// <summary>The component that edits its draft, with its type's own fields.</summary>
    public Type? Fields { get; init; }

    /// <summary>The icon for it when it has no vendor's mark: its provider's icon.</summary>
    public string Glyph => CredentialForm.ProviderGlyph(Provider);
}

/// <summary>
/// Every type of credential, as the Portal shows it, found by the type that a credential is read with.
/// </summary>
internal static class CredentialTypes
{
    public static IReadOnlyList<CredentialTypeDescriptor> All { get; } =
    [
        new(CredentialForm.HttpsToken, "Git", "Username & Token", "Username & Token")
        {
            SourceTypes = [CredentialForm.Git, CredentialForm.Oci],
            RotateLabel = "Rotate secret",
            NewDraft = () => new HttpsTokenDraft(),
            Fields = typeof(HttpsTokenFields)
        },
        new(CredentialForm.SshKey, "Git", "SSH Key", "SSH Key")
        {
            SourceTypes = [CredentialForm.Git],
            GitPrefix = "git@github.com:acme",
            GitPrefixHelp = "SSH addresses — git@github.com:acme or ssh://git@github.com/acme.",
            RotateLabel = "Rotate secret",
            NewDraft = () => new SshKeyDraft(),
            Fields = typeof(SshKeyFields)
        },
        new(CredentialForm.GitHubApp, "GitHub", "GitHub App", "GitHub App")
        {
            SourceTypes = [CredentialForm.Git],
            RotateLabel = "Rotate secret",
            NewDraft = () => new GitHubAppDraft(),
            Fields = typeof(GitHubAppFields)
        },
        new(CredentialForm.AwsRole, "Aws", "Role", "AWS role")
        {
            IsForTargets = true,
            NoSecret = "Nothing to store: the role is assumed with the platform's own identity, and its trust policy is what lets it in.",
            RotateLabel = "Change role",
            NewDraft = () => new AwsRoleDraft(),
            Fields = typeof(AwsRoleFields)
        },
        new(CredentialForm.AwsAccessKey, "Aws", "Access Key", "AWS access key")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new AwsAccessKeyDraft(),
            Fields = typeof(AwsAccessKeyFields)
        },
        // Not rotated: nothing of it is held to replace.
        new(CredentialForm.AwsAmbient, "Aws", "Ambient Identity", "AWS ambient identity")
        {
            IsForTargets = true,
            NoSecret = "Nothing to store: a run uses the identity of the worker it runs on — its instance profile or IRSA.",
            NewDraft = () => new AwsAmbientDraft(),
            Fields = typeof(AwsAmbientFields)
        },
        new(CredentialForm.KubeToken, "Kubernetes", "Service Account Token", "Kubernetes service account token")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new KubeTokenDraft(),
            Fields = typeof(KubeTokenFields)
        },
        new(CredentialForm.KubeConfig, "Kubernetes", "Kubeconfig", "Kubernetes kubeconfig")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new KubeConfigDraft(),
            Fields = typeof(KubeConfigFields)
        },
        new(CredentialForm.KubeClientCertificate, "Kubernetes", "Client Certificate", "Kubernetes client certificate")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new KubeClientCertificateDraft(),
            Fields = typeof(KubeClientCertificateFields)
        },
        new(CredentialForm.AzureServicePrincipal, "Microsoft", "Service Principal", "Azure service principal")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new AzureServicePrincipalDraft(),
            Fields = typeof(AzureServicePrincipalFields)
        },
        // Not rotated: nothing of it is held to replace.
        new(CredentialForm.AzureAmbient, "Microsoft", "Managed Identity", "Azure managed identity")
        {
            IsForTargets = true,
            NoSecret = "Nothing to store: a run uses a managed identity attached to the Worker it runs on — the one with "
                + "this client id, or the Worker's own.",
            NewDraft = () => new AzureAmbientDraft(),
            Fields = typeof(AzureAmbientFields)
        },
        new(CredentialForm.GcpServiceAccountKey, "Google", "Service Account Key", "Google service account key")
        {
            IsForTargets = true,
            RotateLabel = "Rotate key",
            NewDraft = () => new GcpServiceAccountKeyDraft(),
            Fields = typeof(GcpServiceAccountKeyFields)
        },
        // Not rotated: nothing of it is held to replace.
        new(CredentialForm.GcpImpersonation, "Google", "Impersonation", "Google service account, impersonated")
        {
            IsForTargets = true,
            NoSecret = "Nothing to store: the Orchestrator impersonates the account as its own Google identity, which needs "
                + "Service Account Token Creator on it.",
            NewDraft = () => new GcpImpersonationDraft(),
            Fields = typeof(GcpImpersonationFields)
        },
        // Not rotated: nothing of it is held to replace.
        new(CredentialForm.GcpAmbient, "Google", "Worker Identity", "Google worker identity")
        {
            IsForTargets = true,
            NoSecret = "Nothing to store: a run uses the Google identity of the Worker it runs on — its machine's or pod's "
                + "service account.",
            NewDraft = () => new GcpAmbientDraft(),
            Fields = typeof(GcpAmbientFields)
        },
        new(CredentialForm.CloudflareApiToken, "Cloudflare", "API Token", "Cloudflare API token")
        {
            IsForTargets = true,
            RotateLabel = "Rotate secret",
            NewDraft = () => new CloudflareApiTokenDraft(),
            Fields = typeof(CloudflareApiTokenFields)
        },

        // ── Declared by the installation, or made with a webhook: read here, never registered ──

        new(CredentialForm.GitLabToken, "GitLab", "GitLab Token", "GitLab Token"),
        new(CredentialForm.OktaToken, "Okta", "Okta Token", "Okta Token"),
        new(CredentialForm.EntraApp, "Microsoft", "Entra App", "Entra App"),
        new(CredentialForm.SlackApp, "Slack", "Slack App", "Slack App")
        {
            PostsWhere = "It posts the platform's notifications in Slack: in the channels groups add, and in a direct "
                + "message to each person who connects their own Slack. A private channel has to invite the app first."
        },
        new(CredentialForm.TeamsBot, "Microsoft", "Teams Bot", "Teams Bot")
        {
            PostsWhere = "It posts the platform's notifications in Teams: in the channels groups add, and in a chat with "
                + "each person who connects their own Teams. Teams lets it post only where the Lembos app is — uploaded in "
                + "the Teams admin center, installed for people by a setup policy, and added to each team by its owner. "
                + "Download Teams app, under Actions, gives the package to upload."
        },
        new(CredentialForm.SmtpRelay, "Mail", "SMTP Relay", "SMTP Relay"),
        new(CredentialForm.SigningKey, "Webhook", "Signing Key", "Signing Key") { IsWebhookKey = true }
    ];

    private static readonly Dictionary<string, CredentialTypeDescriptor> ByType =
        All.ToDictionary(descriptor => descriptor.Type, StringComparer.Ordinal);

    /// <summary>
    /// The descriptor for the type that a credential is read with. A type that this Portal does not know yet, because
    /// the server is newer, reads by its own name, and nothing is offered for it.
    /// </summary>
    public static CredentialTypeDescriptor Of(string type) =>
        ByType.TryGetValue(type, out var descriptor) ? descriptor : new CredentialTypeDescriptor(type, type, type, type);
}
