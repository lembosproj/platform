using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.Credentials;

/// <summary>
/// What the credential pages and sheets share: the providers and the types under each, the types of source, how each is
/// described, and how a prefix is written for each.
/// </summary>
internal static class CredentialForm
{
    public const string HttpsToken = "HttpsToken";
    public const string GitHubApp = "GitHubApp";
    public const string SshKey = "SshKey";
    public const string GitLabToken = "GitLabToken";
    public const string OktaToken = "OktaToken";
    public const string EntraApp = "EntraApp";
    public const string AwsAccessKey = "AwsAccessKey";
    public const string AwsRole = "AwsRole";
    public const string AwsAmbient = "AwsAmbient";
    public const string KubeConfig = "KubeConfig";
    public const string KubeToken = "KubeToken";
    public const string KubeClientCertificate = "KubeClientCertificate";
    public const string CloudflareApiToken = "CloudflareApiToken";
    public const string AzureServicePrincipal = "AzureServicePrincipal";
    public const string AzureAmbient = "AzureAmbient";
    public const string GcpServiceAccountKey = "GcpServiceAccountKey";
    public const string GcpImpersonation = "GcpImpersonation";
    public const string GcpAmbient = "GcpAmbient";
    public const string SlackApp = "SlackApp";
    public const string TeamsBot = "TeamsBot";
    public const string SmtpRelay = "SmtpRelay";
    public const string SigningKey = "SigningKey";

    public const string Git = "Git";
    public const string Oci = "Oci";

    /// <summary>
    /// Whether the installation's configuration declares it. If it does, only the configuration can change it.
    /// </summary>
    public static bool IsDeclared(this ICredentialOriginFields origin) => !origin.IsEditable;

    /// <summary>
    /// When its secret was last written. Null for one the installation declares, or for a type that holds no secret.
    /// </summary>
    public static DateTimeOffset? RotatedAt(this ICredentialOriginFields origin) =>
        (origin as IPortalOriginFields)?.RotatedAt;

    /// <summary>
    /// The providers whose systems a credential proves the platform to, with the types the Portal registers under each.
    /// The list is filtered by provider, and a new credential is chosen under one. Some types are not offered here, but
    /// the list can still be filtered by their provider. The installation declares the Entra app and the GitLab and
    /// Okta tokens for the directory, the Slack app and the Teams bot for notifications, and the mail relay for the
    /// platform's mail. The Teams bot is an Entra app, so it is under Microsoft. A webhook's signing key is made with
    /// its webhook. Microsoft offers the types that reach Azure subscriptions, and Google the types that reach GCP
    /// projects.
    /// </summary>
    public static IReadOnlyList<(string Value, string Label, IReadOnlyList<string> Types)> Providers { get; } =
    [
        ("Git", "Git", [HttpsToken, SshKey]),
        ("GitHub", "GitHub", [GitHubApp]),
        ("Aws", "AWS", [AwsRole, AwsAccessKey, AwsAmbient]),
        ("Kubernetes", "Kubernetes", [KubeToken, KubeConfig, KubeClientCertificate]),
        ("Cloudflare", "Cloudflare", [CloudflareApiToken]),
        ("GitLab", "GitLab", []),
        ("Microsoft", "Microsoft", [AzureServicePrincipal, AzureAmbient]),
        ("Google", "Google", [GcpServiceAccountKey, GcpImpersonation, GcpAmbient]),
        ("Okta", "Okta", []),
        ("Slack", "Slack", []),
        ("Mail", "Mail", []),
        ("Webhook", "Webhook", [])
    ];

    /// <summary>The providers a credential can be registered under in the Portal.</summary>
    public static IEnumerable<(string Value, string Label, IReadOnlyList<string> Types)> Registrable =>
        Providers.Where(provider => provider.Types.Count > 0);

    public static IReadOnlyList<(string Value, string Label)> ProviderFilter { get; } =
        [.. Providers.Select(provider => (provider.Value, provider.Label))];

    public static string ProviderLabel(string provider) =>
        Providers.FirstOrDefault(entry => entry.Value == provider).Label ?? provider;

    public static IReadOnlyList<string> TypesOf(string provider) =>
        Providers.FirstOrDefault(entry => entry.Value == provider).Types ?? [];

    public static IReadOnlyList<(string Value, string Label)> Purposes { get; } =
    [
        ("SourceAccess", "Source Access"),
        ("Directory", "Directory"),
        ("ExecutionTarget", "Execution Targets"),
        ("Notifications", "Notifications"),
        ("Mail", "Mail"),
        ("Webhook", "Webhooks")
    ];

    /// <summary>
    /// The credential types that the server says a target of <paramref name="targetType"/> takes (ADR011), in the order
    /// this Portal offers them: a role before a key. Empty for a target type that no credential reaches yet.
    /// </summary>
    public static IReadOnlyList<string> AcceptedBy(
        IReadOnlyList<IListExecutionTargetTypes_ExecutionTargetTypes> types,
        string targetType) =>
    [
        .. (types.FirstOrDefault(each => each.Type.ToString() == targetType)?.CredentialTypes ?? [])
            .OrderBy(type => OfferRank(type))
    ];

    private static int OfferRank(string type)
    {
        var offered = Providers.SelectMany(provider => provider.Types).ToList();
        var rank = offered.IndexOf(type);
        return rank < 0 ? offered.Count : rank;
    }

    /// <summary>
    /// Who a credential authenticates as, in one line under its type: an app by its id, a role by its ARN, a key by its
    /// id, anything else by its user or where it was issued. On a page, <c>CredentialIdentityProperties</c> shows the
    /// same facts as rows.
    /// </summary>
    public static string? IdentityLine(ICredentialIdentityFields identity) => identity switch
    {
        IGitHubAppIdentityFields app => $"app {app.AppId}",
        IEntraAppIdentityFields entra => $"app {entra.ClientId}",
        ITeamsBotIdentityFields bot => $"app {bot.AppId}",
        IAwsRoleIdentityFields role => role.RoleArn,
        IAwsAccessKeyIdentityFields key => key.AccessKeyId,
        IHttpsTokenIdentityFields https => https.Username,
        ISshKeyIdentityFields ssh => ssh.User,
        ISmtpRelayIdentityFields relay => relay.Login ?? relay.Url,
        IGitLabTokenIdentityFields gitlab => gitlab.Url,
        IOktaTokenIdentityFields okta => okta.Url,
        IKubeTokenIdentityFields token => token.ServerUrl,
        IKubeClientCertificateIdentityFields certificate => certificate.ServerUrl,
        ICloudflareApiTokenIdentityFields cloudflare => cloudflare.AccountId is { } account ? $"account {account}" : "a user's token",
        IAzureServicePrincipalIdentityFields principal => $"app {principal.ClientId}",
        IAzureAmbientIdentityFields ambient => ambient.IdentityClientId is { } attached ? $"identity {attached}" : "the worker's own",
        IGcpServiceAccountKeyIdentityFields key => key.ServiceAccount,
        IGcpImpersonationIdentityFields impersonation => impersonation.ServiceAccount,
        IGcpAmbientIdentityFields => "the worker's own",
        _ => null
    };

    // ── What it opens ──

    public static string SourceTypeLabel(string sourceType) => sourceType == Oci ? "OCI registry" : "Git repositories";

    /// <summary>The types of source a type of credential can open, with how each is named.</summary>
    public static IReadOnlyList<(string Value, string Label)> SourceTypesFor(CredentialTypeDescriptor type) =>
        [.. type.SourceTypes.Select(sourceType => (sourceType, SourceTypeLabel(sourceType)))];

    public static string PrefixPlaceholder(string sourceType, CredentialTypeDescriptor type) =>
        sourceType == Oci ? "ghcr.io/acme" : type.GitPrefix;

    /// <summary>
    /// What the prefixes mean, shown where they are typed. It explains the boundary rule and the override in
    /// particular, because a reader would otherwise assume that they work differently.
    /// </summary>
    public static string PrefixHelp(string sourceType, CredentialTypeDescriptor type) =>
        (sourceType == Oci ? "Registry hosts and paths, as an image reference writes them." : type.GitPrefixHelp)
        + " Add several organisations, or single repositories — press Enter after each. A credential with a longer "
        + "prefix is used instead of this one for what it covers.";

    /// <summary>
    /// What a credential is used for, as the list shows it: the sources it opens, by their first prefix, then each
    /// other use by name. So a relay or a Slack app reads as what it does, not as a credential that opens nothing.
    /// </summary>
    public static IReadOnlyList<string> UsedFor(IReadOnlyList<string> purposes, IReadOnlyList<ICredentialSourceAccessFields> sourceAccess) =>
    [
        .. purposes.Select(purpose => purpose switch
        {
            "SourceAccess" when FirstPrefix(sourceAccess) is { } first =>
                PrefixCount(sourceAccess) > 1 ? $"{first} and {PrefixCount(sourceAccess) - 1} more" : first,
            "Mail" => "The platform's mail",
            _ => Purposes.FirstOrDefault(entry => entry.Value == purpose).Label ?? purpose
        })
    ];

    /// <summary>The first prefix it opens. A list uses it to name where a credential goes.</summary>
    public static string? FirstPrefix(IReadOnlyList<ICredentialSourceAccessFields> sourceAccess) =>
        sourceAccess.SelectMany(access => access.UrlPrefixes).FirstOrDefault();

    public static int PrefixCount(IReadOnlyList<ICredentialSourceAccessFields> sourceAccess) =>
        sourceAccess.Sum(access => access.UrlPrefixes.Count);

    /// <summary>What its issuer answered at the last check, or "Checking…" while a check is asked for.</summary>
    public static string Accepted(VerificationStatus status, DateTimeOffset? checkRequestedAt) =>
        checkRequestedAt is not null ? "Checking…" : StatusPresentation.Label(status);

    /// <summary>Why a signing key has no answer where every other credential has one (ADR020).</summary>
    public const string SigningKeyNotChecked =
        "Not checked: Lembos generated it, so nothing issued it to ask. Whether its endpoint takes what it signs is its webhook's state.";

    /// <summary>
    /// The icon for a provider that has no vendor's mark: the envelope for the mail relay, the webhook icon for a
    /// signing key, and a key for everything else.
    /// </summary>
    public static string ProviderGlyph(string provider) => provider switch
    {
        "Mail" => LembosIcons.Ui.Email,
        "Webhook" => LembosIcons.Ui.Webhook,
        _ => LembosIcons.Credential
    };

    public static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
