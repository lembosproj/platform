using Lembos.Core.Configuration;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>The credentials the installation declares, as the platform contract hands them over (ADR018).</summary>
public sealed class CredentialsConfig : IValidatableConfig
{
    public const string SectionName = "Credentials";

    /// <summary>Each is the credential <c>&lt;namespace&gt;/&lt;key&gt;</c>, <c>platform</c> by default.</summary>
    public Dictionary<string, InstallationCredentialConfig> Installation { get; set; } = [];

    /// <remarks>
    /// Checks only what cannot wait for the reconcile: a missing secret would otherwise be found by the first workflow,
    /// not at startup. The domain checks the rest, as it does for a credential registered in the Portal.
    /// </remarks>
    public IEnumerable<string> Validate()
    {
        foreach (var (name, credential) in Installation)
        {
            var key = $"{SectionName}:Installation:{name}";

            if (credential.HoldsSecret && string.IsNullOrWhiteSpace(credential.Secret))
                yield return $"{key}:Secret is empty, so the credential would present nothing.";

            foreach (var sourceType in credential.SourceAccess.Keys.Where(type => type is not ("Git" or "Oci")))
                yield return $"{key}:SourceAccess:{sourceType} is not a type of source: Git or Oci.";
        }

        // One directory, read with one credential (ADR010): two would leave the sync choosing between them.
        if (Installation.Where(entry => entry.Value.Directory).Select(entry => entry.Key).ToList() is { Count: > 1 } readers)
        {
            yield return $"{SectionName}:Installation: {string.Join(", ", readers)} are each marked as reading the "
                         + "directory. One credential reads it.";
        }

        // One workspace the platform posts to: two would leave every delivery choosing which app speaks.
        if (Installation.Where(entry => entry.Value is { Notifications: true, IsSlackApp: true }).Select(entry => entry.Key).ToList()
            is { Count: > 1 } posting)
        {
            yield return $"{SectionName}:Installation: {string.Join(", ", posting)} are each marked as posting "
                         + "notifications. One Slack app posts them.";
        }

        // One tenant's Teams, for the same reason: two bots would leave every delivery choosing which speaks.
        if (Installation.Where(entry => entry.Value is { Notifications: true, IsTeamsBot: true }).Select(entry => entry.Key).ToList()
            is { Count: > 1 } bots)
        {
            yield return $"{SectionName}:Installation: {string.Join(", ", bots)} are each marked as posting "
                         + "notifications. One Teams bot posts them.";
        }

        // One relay the platform's mail leaves through: two would leave every message choosing which.
        if (Installation.Where(entry => entry.Value.Mail).Select(entry => entry.Key).ToList() is { Count: > 1 } sending)
        {
            yield return $"{SectionName}:Installation: {string.Join(", ", sending)} are each marked as sending "
                         + "mail. One relay sends it.";
        }

        // Email notifications are sent as the platform's mail is, so the relay offering them is the one that sends it.
        foreach (var (name, _) in Installation.Where(entry => entry.Value is { Notifications: true, Mail: false, Posts: false }))
        {
            yield return $"{SectionName}:Installation:{name} is marked as sending notifications but not mail. Email "
                         + "notifications go out through the relay that sends the platform's mail.";
        }
    }
}

public sealed class InstallationCredentialConfig
{
    /// <summary>The name of a <c>CredentialType</c>.</summary>
    public string Type { get; set; } = "HttpsToken";

    /// <summary>The namespace it is named in; <c>platform</c> when empty.</summary>
    public string? Namespace { get; set; }

    /// <summary>The owning group's name; the built-in Platform group when empty.</summary>
    public string? Owner { get; set; }

    public string? Description { get; set; }
    public string? Username { get; set; }
    public string? AppId { get; set; }
    public string? ApiUrl { get; set; }
    public string? HostKeyFingerprint { get; set; }

    /// <summary>An Entra application's tenant, or a Teams bot's.</summary>
    public string? TenantId { get; set; }

    public string? RoleArn { get; set; }

    public string? ExternalId { get; set; }

    /// <summary>A <c>KubeClientCertificate</c>'s certificate, PEM; its key is the secret.</summary>
    public string? ClientCertificate { get; set; }

    /// <summary>
    /// Where an <c>HttpsToken</c>, a <c>GitLabToken</c> or an <c>OktaToken</c> was issued, which is where its check
    /// asks. For an <c>SmtpRelay</c>, where the relay is: <c>smtp://host:port</c>, or <c>smtps://</c>.
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    /// How the connection to an <c>SmtpRelay</c> is protected: <c>StartTls</c> (default), <c>Tls</c> or <c>None</c>.
    /// </summary>
    public string? Security { get; set; }

    /// <summary>The host an <c>SshKey</c> authenticates to.</summary>
    public string? Host { get; set; }

    /// <summary>
    /// For an AWS credential, an <c>AzureServicePrincipal</c> or a Google key or impersonation, an emulator that takes
    /// the place of the cloud. Its check asks there.
    /// </summary>
    public string? EmulatorUrl { get; set; }

    /// <summary>
    /// For an AWS credential, the partition it was issued in — <c>aws</c> when empty. For a Google credential, its
    /// universe — <c>googleapis.com</c> when empty.
    /// </summary>
    public string? Cloud { get; set; }

    /// <summary>The Google service account a key belongs to, or that an impersonation acts as.</summary>
    public string? ServiceAccount { get; set; }

    /// <summary>The Cloudflare account an API token was issued in.</summary>
    public string? AccountId { get; set; }

    /// <summary>The API server a <c>KubeToken</c> or <c>KubeClientCertificate</c> was issued by, and its CA.</summary>
    public string? ServerUrl { get; set; }

    public string? CertificateAuthority { get; set; }

    /// <summary>
    /// Whether the platform's directory is read with it. The contract sets it from
    /// <c>platform:directory:credential</c>, never by hand.
    /// </summary>
    public bool Directory { get; set; }

    /// <summary>
    /// Whether the platform's notifications go out through it (ADR019). A <c>SlackApp</c> or a <c>TeamsBot</c> posts
    /// them, and the relay that sends the platform's mail sends them as email.
    /// </summary>
    public bool Notifications { get; set; }

    internal bool IsSlackApp => string.Equals(Type, "SlackApp", StringComparison.OrdinalIgnoreCase);

    internal bool IsTeamsBot => string.Equals(Type, "TeamsBot", StringComparison.OrdinalIgnoreCase);

    internal bool Posts => IsSlackApp || IsTeamsBot;

    /// <summary>Whether it has a secret to present, by the domain's rule for its type.</summary>
    /// <remarks>
    /// Asked of the domain rather than listed here: a copy of the list fell behind when the Azure and Google types
    /// came, and refused at startup the credentials the domain takes without a secret. A type the domain does not
    /// know is held to need one; seeding refuses it with the list of types.
    /// </remarks>
    internal bool HoldsSecret =>
        !Enum.TryParse<CredentialType>(Type, ignoreCase: true, out var type)
        || CredentialIdentity.HoldsSecretFor(type, signsIn: !string.IsNullOrWhiteSpace(Username));

    /// <summary>Whether the platform's mail is sent through it — an <c>SmtpRelay</c> (ADR019).</summary>
    public bool Mail { get; set; }

    /// <summary>URL prefixes keyed by type of source, <c>Git</c> or <c>Oci</c>.</summary>
    public Dictionary<string, List<string>> SourceAccess { get; set; } = [];

    /// <summary>
    /// The token, a private key, a client secret, an AWS secret access key, a Google service account key or a kubeconfig,
    /// held here and nowhere else.
    /// None for a type that holds no secret: see <see cref="HoldsSecret"/>.
    /// </summary>
    public string? Secret { get; set; }

    /// <summary>Deliberately says nothing, so an interpolated one cannot reach a log.</summary>
    public override string ToString() => $"{Type} credential";
}
