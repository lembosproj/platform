using System.Text.RegularExpressions;
using Lembos.Core;
using Microsoft.Extensions.Configuration;

namespace Lembos.AppHost.Platform;

/// <summary>Refuses to start on a platform contract that cannot mean what it says.</summary>
/// <remarks>
/// All failures are collected before any is thrown, so a first checkout is fixed in one restart, not one restart per
/// failure.
/// </remarks>
internal static class PlatformConfigurationValidator
{
    internal const string DirectorySourced = "DirectorySourced";
    internal const string SelfManaged = "SelfManaged";

    /// <summary>The sign-in types a directory can be read through.</summary>
    internal static readonly string[] DirectoryTypes = ["GitHub", "GitLab", "Entra", "Okta"];

    internal static void Validate(PlatformConfig platform, IConfiguration configuration)
    {
        List<string> failures = [];

        ValidateUserManagement(platform, failures);
        ValidateDirectory(platform, failures);
        ValidateGateway(platform, failures);
        ValidateTranscripts(platform, failures);
        ValidateAudit(platform, failures);
        ValidateDrift(platform, failures);
        ValidateDocumentation(platform, failures);
        ValidateMcp(platform, failures);
        ValidateSampleData(platform, failures);
        ValidateSignIn(platform, failures);
        ValidateCredentials(platform, failures);
        ValidateSecrets(platform, configuration, failures);

        if (failures.Count is 0)
            return;

        throw new InvalidOperationException(
            $"The platform configuration is not valid:{Environment.NewLine}"
            + string.Join(Environment.NewLine, failures.Select(failure => $"  - {failure}")));
    }

    private static void ValidateUserManagement(PlatformConfig platform, List<string> failures)
    {
        var mode = platform.UserManagement.Mode;

        if (!string.Equals(mode, SelfManaged, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mode, DirectorySourced, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"platform:userManagement:mode is '{mode}'. It must be '{SelfManaged}' or "
                + $"'{DirectorySourced}'. An unrecognised value would be forwarded to four services, each of "
                + "which would fall back to its own default — and they would not have to agree.");
        }

        string[] defaultRoles = ["None", "Viewer", "Contributor", "Maintainer"];

        if (!defaultRoles.Contains(platform.UserManagement.DefaultRole, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add(
                $"platform:userManagement:defaultRole is '{platform.UserManagement.DefaultRole}'. It is the role a person "
                + $"starts with: {string.Join(", ", defaultRoles)}.");
        }

        if (string.IsNullOrWhiteSpace(platform.UserManagement.BootstrapAdmin.Email))
        {
            failures.Add(
                "platform:userManagement:bootstrapAdmin:email is empty. Identity would seed an account "
                + "nobody can sign in as, and the Orchestrator would seed no principal at all — leaving an "
                + "installation with no way to configure itself.");
        }
        else if (!platform.UserManagement.BootstrapAdmin.Email.Contains('@'))
        {
            failures.Add(
                $"platform:userManagement:bootstrapAdmin:email is '{platform.UserManagement.BootstrapAdmin.Email}', "
                + "which is not an address. Identity requires a unique email per account and will refuse it.");
        }
    }

    private static void ValidateDirectory(PlatformConfig platform, List<string> failures)
    {
        var directorySourced = string.Equals(
            platform.UserManagement.Mode, DirectorySourced, StringComparison.OrdinalIgnoreCase);

        // The check worth having most. A directory-sourced platform with no directory refuses every
        // invitation, provisions nobody, and looks entirely healthy while doing it.
        var entry = directorySourced ? platform.Integrations.FindSignIn(platform.Directory.Provider) : null;

        if (directorySourced && entry is null)
        {
            failures.Add(
                $"platform:userManagement:mode is 'DirectorySourced' but platform:directory:provider "
                + $"'{platform.Directory.Provider}' names no enabled entry under platform:integrations:signIn, so no "
                + "directory is read. Nobody would ever be onboarded, and invitations are refused in this mode — "
                + "enable that entry, or use 'SelfManaged'.");
        }
        else if (entry is { } named && !DirectoryTypes.Contains(named.Value.Type, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add(
                $"platform:directory:provider names '{named.Key}', {Article.Before(named.Value.Type)} sign-in, and no directory is "
                + $"read through that type. Types a directory is read through: {string.Join(", ", DirectoryTypes)}.");
        }
        else if (entry is { } read)
        {
            ValidateDirectorySource(platform.Directory, read.Key, read.Value, failures);
            ValidateDirectoryCredential(platform, read.Value.Type, failures);
        }

        if (platform.Directory.SyncInterval <= TimeSpan.Zero)
        {
            failures.Add(
                $"platform:directory:syncInterval is {platform.Directory.SyncInterval}. Temporal rejects a "
                + "schedule with a non-positive interval, so the sync would never be registered.");
        }

        var deprovisioning = platform.Directory.Deprovisioning;

        if (deprovisioning.MaxRatio is <= 0 or > 1)
        {
            failures.Add(
                $"platform:directory:deprovisioning:maxRatio is {deprovisioning.MaxRatio}. It is a share of "
                + "the known roster and must be greater than 0 and at most 1. Zero would archive nobody ever; "
                + "above 1 would disable the ratio limb of the guard entirely.");
        }

        if (deprovisioning.MaxAbsolute < 0)
        {
            failures.Add(
                $"platform:directory:deprovisioning:maxAbsolute is {deprovisioning.MaxAbsolute}, which is "
                + "negative. Use 0 to refuse every departure.");
        }

        if (deprovisioning.MinimumRosterForRatio < 0)
        {
            failures.Add(
                $"platform:directory:deprovisioning:minimumRosterForRatio is "
                + $"{deprovisioning.MinimumRosterForRatio}, which is negative.");
        }
    }

    private static void ValidateTranscripts(PlatformConfig platform, List<string> failures)
    {
        // A negative age would make every transcript due the moment its step ended.
        if (platform.Transcripts.Retention < TimeSpan.Zero)
        {
            failures.Add(
                $"platform:transcripts:retention is {platform.Transcripts.Retention}. It must be zero, to keep "
                + "every step transcript, or more.");
        }
    }

    private static void ValidateDrift(PlatformConfig platform, List<string> failures)
    {
        // A negative interval would make every placement due the moment it was checked.
        if (platform.Drift.Interval < TimeSpan.Zero)
        {
            failures.Add(
                $"platform:drift:interval is {platform.Drift.Interval}. It must be zero, to turn the sweep off, or more.");
        }
    }

    private static void ValidateMcp(PlatformConfig platform, List<string> failures)
    {
        // Identity refuses these too, as it starts. Said here by the name the operator wrote.
        foreach (var uri in platform.Mcp.RedirectUris)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps
                || address.Fragment.Length > 0)
            {
                failures.Add(
                    $"platform:mcp:redirectUris contains '{uri}'. It must be a whole https address, such as "
                    + "https://claude.ai/api/mcp/auth_callback, without a fragment.");
            }
        }
    }

    private static void ValidateDocumentation(PlatformConfig platform, List<string> failures)
    {
        // A limit of zero would refuse every folder, and read as documentation that is broken rather than turned off.
        var documentation = platform.Documentation;

        foreach (var (key, value) in new[]
                 {
                     ("maxPages", documentation.MaxPages),
                     ("maxPageMegabytes", documentation.MaxPageMegabytes),
                     ("maxImageMegabytes", documentation.MaxImageMegabytes),
                     ("maxFolderMegabytes", documentation.MaxFolderMegabytes)
                 })
        {
            if (value < 1)
                failures.Add($"platform:documentation:{key} is {value}. It must be 1 or more.");
        }

        // A configuration Postgres does not have would fail every search, and every page the trigger indexes.
        string[] languages =
        [
            "simple", "arabic", "armenian", "basque", "catalan", "danish", "dutch", "english", "finnish", "french",
            "german", "greek", "hindi", "hungarian", "indonesian", "irish", "italian", "lithuanian", "nepali",
            "norwegian", "portuguese", "romanian", "russian", "serbian", "spanish", "swedish", "tamil", "turkish",
            "yiddish"
        ];

        if (!languages.Contains(documentation.SearchLanguage?.Trim().ToLowerInvariant() ?? string.Empty))
        {
            failures.Add(
                $"platform:documentation:searchLanguage is '{documentation.SearchLanguage}'. It must be a Postgres text "
                + $"search configuration: {string.Join(", ", languages)}.");
        }
    }

    private static void ValidateSampleData(PlatformConfig platform, List<string> failures)
    {
        var sample = platform.SampleData;
        string[] clouds = [SampleDataSection.AwsCloud, SampleDataSection.AzureCloud];

        if (!clouds.Contains(sample.Cloud, StringComparer.Ordinal))
            failures.Add($"platform:sampleData:cloud is '{sample.Cloud}'. It takes {string.Join(", ", clouds)}.");

        if (sample.EmailDomain is { Length: > 0 } domain
            && (Uri.CheckHostName(domain) != UriHostNameType.Dns || !domain.Contains('.')))
            failures.Add($"platform:sampleData:emailDomain is '{domain}', which is not a domain such as try.example.com.");

        if (sample.IngressDomain is { Length: > 0 } ingressDomain
            && (Uri.CheckHostName(ingressDomain) != UriHostNameType.Dns || !ingressDomain.Contains('.')))
            failures.Add($"platform:sampleData:ingressDomain is '{ingressDomain}', which is not a domain such as dev.localhost.");

        if (sample.IngressPort is < 1 or > 65535)
            failures.Add($"platform:sampleData:ingressPort is {sample.IngressPort}. It is a port, from 1 to 65535.");

        if (sample.Cloud == SampleDataSection.AzureCloud && sample.Azure.SubscriptionId is { Length: > 0 }
            && (sample.Azure.Location is not { Length: > 0 } || sample.Azure.KubernetesVersion is not { Length: > 0 }))
        {
            failures.Add(
                "platform:sampleData:azure:subscriptionId names a real subscription, so platform:sampleData:azure:location "
                + "and platform:sampleData:azure:kubernetesVersion must name a region it has room in and a version AKS "
                + "offers there. The defaults suit only the emulator.");
        }

        // Checked here, where the key can be named: the seeder would refuse a malformed id only at startup, inside a
        // transaction that then seeds nothing.
        foreach (var (key, value) in new[]
                 {
                     ("subscriptionId", sample.Azure.SubscriptionId),
                     ("clientId", sample.Azure.ClientId),
                     ("tenantId", sample.Azure.TenantId)
                 })
        {
            if (value is { Length: > 0 } && !Guid.TryParse(value, out _))
                failures.Add($"platform:sampleData:azure:{key} is '{value}', which is not a GUID.");
        }

        if (sample.Aws.AccountId is { Length: > 0 } account
            && !Regex.IsMatch(account, @"^\d{12}$"))
            failures.Add($"platform:sampleData:aws:accountId is '{account}'. It is an account's twelve digits.");

        if (sample.Aws.RoleArn is { Length: > 0 } role
            && !Regex.IsMatch(role, @"^arn:[a-z-]+:iam::\d{12}:role/.+$"))
            failures.Add($"platform:sampleData:aws:roleArn is '{role}'. It is a role's ARN, such as arn:aws:iam::123456789012:role/lembos-sample.");
    }

    private static void ValidateAudit(PlatformConfig platform, List<string> failures)
    {
        // A negative age would make every entry due the moment it was written, the sweep's own record included.
        if (platform.Audit.Retention < TimeSpan.Zero)
        {
            failures.Add(
                $"platform:audit:retention is {platform.Audit.Retention}. It must be zero, to keep every audit "
                + "entry, or more.");
        }

        if (platform.Audit.KeepPerEntity < 0)
        {
            failures.Add(
                $"platform:audit:keepPerEntity is {platform.Audit.KeepPerEntity}. It must be zero, for no floor, or "
                + "more.");
        }
    }

    /// <summary>The names the gateway publishes, checked against what can actually answer on them.</summary>
    /// <remarks>
    /// Each of these failures is otherwise silent: the hostname resolves, the gateway has no route for it, and the
    /// service behind it is healthy. The first sign is that nobody can sign in, and no log says why.
    /// </remarks>
    private static void ValidateGateway(PlatformConfig platform, List<string> failures)
    {
        var gateway = platform.Gateway;

        if (!gateway.Enabled)
            return;

        if (gateway.HttpPort == gateway.HttpsPort)
        {
            failures.Add(
                $"platform:gateway:httpPort and platform:gateway:httpsPort are both {gateway.HttpPort}. "
                + "The gateway binds both, and the second bind is what fails.");
        }

        // Four listeners on one machine, two of them the gateway's. A collision here does not read as one:
        // whichever process binds second fails, and which one that is depends on start order — so the
        // symptom is the gateway dying on one run and Identity's internal listener on the next.
        var identityPort = platform.Identity.InternalPort;
        var orchestratorPort = platform.Orchestrator.InternalPort;

        if (identityPort == gateway.HttpPort || identityPort == gateway.HttpsPort)
        {
            failures.Add(
                $"platform:identity:internalPort is {identityPort}, which is also a port the gateway binds. One of "
                + "the two processes will fail to start, and which one depends on the order they are "
                + "brought up in.");
        }

        if (orchestratorPort == gateway.HttpPort || orchestratorPort == gateway.HttpsPort || orchestratorPort == identityPort)
        {
            failures.Add(
                $"platform:orchestrator:internalPort is {orchestratorPort}, which is also a port the gateway or Identity's "
                + "internal listener binds. One of the processes will fail to start, and which one depends on the "
                + "order they are brought up in.");
        }

        // The certificate is the constraint, and it is easy to miss because nothing about the setting says
        // so. The ASP.NET Core development certificate carries the single-label wildcard *.dev.localhost, so
        // 'dev.localhost' works and 'lembos.dev.localhost' does not — portal.lembos.dev.localhost is two
        // labels deep and no wildcard in that certificate covers it. The result is a browser warning on
        // every page and an OpenID Connect handler that refuses the issuer outright.
        if (!string.Equals(gateway.Domain, "dev.localhost", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"platform:gateway:domain is '{gateway.Domain}'. Only 'dev.localhost' is served by the "
                + "ASP.NET Core development certificate, whose subject alternative names include the "
                + "single-label wildcard *.dev.localhost — a deeper name, or a different zone, needs a "
                + "certificate supplied for it and is not something this host can generate. Set "
                + "platform:gateway:enabled to false to address the services by their own endpoints instead.");
        }

        foreach (var (component, host) in gateway.Hosts)
        {
            // Publishable rather than Names: a hostname can front something the contract sends no settings
            // to — the mail, webhook and Temporal interfaces and the cloud emulator's console.
            if (!PlatformComponents.Publishable.Contains(component))
            {
                failures.Add(
                    $"platform:gateway:hosts names '{component}', which nothing in this platform publishes. "
                    + $"It must be one of {string.Join(", ", PlatformComponents.Publishable)}. A name nothing "
                    + "matches produces no route and no error — the hostname simply answers nothing.");
            }

            if (host.Contains('.', StringComparison.Ordinal))
            {
                failures.Add(
                    $"platform:gateway:hosts:{component} is '{host}'. It is a single label, joined to "
                    + $"platform:gateway:domain — '{host}.{gateway.Domain}' is two labels deeper than the "
                    + "wildcard the development certificate carries, so nothing would trust it.");
            }
        }
    }

    /// <summary>
    /// The settings the Worker needs to read the directory that only the contract holds: the group, and the sign-in
    /// entry's own settings, such as Okta's <c>url</c>.
    /// </summary>
    /// <remarks>
    /// Checked here rather than left to the Worker, which would refuse to start without them. The Worker starts last,
    /// so its refusal would be found last, and it could name only its own keys.
    /// </remarks>
    private static void ValidateDirectorySource(
        DirectorySection directory,
        string name,
        SignInProvider entry,
        List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(directory.Group))
        {
            failures.Add(
                $"platform:directory:group is empty, and {Article.Before(entry.Type)} directory reads "
                + (entry.Type switch
                {
                    "GitHub" => "the members of organisations: name them, comma-separated, such as acme.",
                    "GitLab" => "one group's members: its full path, such as acme/engineering.",
                    "Entra" => "one group's members: its object id, a GUID.",
                    _ => "one group's members: its name, as Okta's groups claim carries it, such as Engineering."
                }));
        }

        if (entry.Type is "Okta" && string.IsNullOrWhiteSpace(entry.Url))
            failures.Add($"platform:integrations:signIn:{name}:url is empty, and the Okta directory reads that org.");
    }

    /// <summary>
    /// The credential the directory is read with: named, declared, enabled, and of the type the provider reads with.
    /// </summary>
    /// <remarks>
    /// Checked here rather than left to the first sync. The sync would fail at every interval, with the reason in a
    /// workflow that nobody watches, and the platform would provision nobody.
    /// </remarks>
    private static void ValidateDirectoryCredential(PlatformConfig platform, string providerType, List<string> failures)
    {
        var wanted = providerType switch
        {
            "GitHub" => "GitHubApp",
            "Entra" => "EntraApp",
            "GitLab" => "GitLabToken",
            _ => "OktaToken"
        };

        if (string.IsNullOrWhiteSpace(platform.Directory.Credential))
        {
            failures.Add(
                $"platform:directory:credential is empty, and {Article.Before(providerType)} directory is read with {Article.Before(wanted)} "
                + "credential: declare one under platform:integrations:credentials and name it here.");
            return;
        }

        var declared = platform.Integrations.Credentials
            .Where(entry => string.Equals(entry.Key, platform.Directory.Credential, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (KeyValuePair<string, InstallationCredential>?)entry)
            .FirstOrDefault();

        if (declared is not { Value.Enabled: true } credential)
        {
            failures.Add(
                $"platform:directory:credential names '{platform.Directory.Credential}', which no enabled entry under "
                + "platform:integrations:credentials declares.");
        }
        else if (!string.Equals(credential.Value.Type, wanted, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"platform:directory:credential names '{credential.Key}', {Article.Before(credential.Value.Type)} credential, and a "
                + $"{providerType} directory is read with {Article.Before(wanted)}.");
        }
        else if (wanted == "EntraApp"
                 && (string.IsNullOrWhiteSpace(credential.Value.TenantId) || string.IsNullOrWhiteSpace(credential.Value.AppId)))
        {
            failures.Add(
                $"platform:integrations:credentials:{credential.Key} needs tenantId and appId — the Entra application's "
                + "tenant and client id — to read the directory.");
        }
    }

    /// <summary>
    /// What only the contract can check about a sign-in entry: its name. Identity checks the rest, such as the type's
    /// settings and the issuer, at its own startup, once for the app host and the chart alike.
    /// </summary>
    private static void ValidateSignIn(PlatformConfig platform, List<string> failures)
    {
        foreach (var (name, entry) in platform.Integrations.SignIn)
        {
            if (!entry.Enabled)
                continue;

            // Part of two secrets' names, a configuration key and the sign-in callback's address.
            if (name.Length is 0 || !char.IsAsciiLetter(name[0])
                || !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-'))
            {
                failures.Add(
                    $"platform:integrations:signIn:{name} is not a usable name: a letter, then letters, digits and "
                    + "'-', because it names the entry's secrets and its sign-in address.");
            }
        }
    }

    /// <summary>
    /// What only the contract can check about the installation credentials: each one's name and namespace, the types
    /// of source it says it opens, and which credentials send mail and notifications. The Orchestrator checks the rest,
    /// such as the identity each type needs and how each prefix is written, when it reconciles the credential.
    /// </summary>
    private static void ValidateCredentials(PlatformConfig platform, List<string> failures)
    {
        foreach (var (name, entry) in platform.Integrations.Credentials)
        {
            if (!entry.Enabled)
                continue;

            // Part of a secret's name, a configuration key and the credential's own name, <namespace>/<name>.
            if (name.Length is 0 or > 63 || !char.IsAsciiLetterLower(name[0])
                || !name.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '-'))
            {
                failures.Add(
                    $"platform:integrations:credentials:{name} is not a usable name: a lower-case letter, then lower-case "
                    + "letters, digits and '-', because it names the credential's secret and the credential itself.");
            }

            // The first half of the credential's name, so written as one: what the Portal would accept as a namespace.
            if (entry.Namespace is { Length: > 0 } ns
                && (ns.Length > 63 || !char.IsAsciiLetterLower(ns[0]) || ns.EndsWith('-')
                    || !ns.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '-')))
            {
                failures.Add(
                    $"platform:integrations:credentials:{name}:namespace '{ns}' is not a usable namespace: lower-case "
                    + "letters, digits and '-', starting with a letter.");
            }

            foreach (var (sourceType, prefixes) in entry.Uses.SourceAccess)
            {
                if (sourceType is not ("Git" or "Oci"))
                {
                    failures.Add(
                        $"platform:integrations:credentials:{name}:uses:sourceAccess:{sourceType} is not a type of source: "
                        + "Git or Oci.");
                }
                else if (prefixes.Count == 0 || prefixes.Any(string.IsNullOrWhiteSpace))
                {
                    failures.Add(
                        $"platform:integrations:credentials:{name}:uses:sourceAccess:{sourceType} needs at least one URL "
                        + "prefix, and none empty.");
                }
            }

            var posts = string.Equals(entry.Type, "SlackApp", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(entry.Type, "TeamsBot", StringComparison.OrdinalIgnoreCase);
            var relay = string.Equals(entry.Type, "SmtpRelay", StringComparison.OrdinalIgnoreCase);

            if (entry.Uses.Notifications && !posts && !relay)
            {
                failures.Add(
                    $"platform:integrations:credentials:{name}:uses:notifications is set on {Article.Before(entry.Type)}. Notifications "
                    + "are posted with a SlackApp's bot token or a TeamsBot, or sent as email through an SmtpRelay.");
            }

            // Email notifications are sent as the platform's mail is, so the relay offering them is the one that sends it.
            if (entry.Uses.Notifications && relay && !entry.Uses.Mail)
            {
                failures.Add(
                    $"platform:integrations:credentials:{name}:uses:notifications is set without uses:mail. Email "
                    + "notifications go out through the relay that sends the platform's mail.");
            }
        }

        foreach (var (name, entry) in platform.Integrations.Credentials.Where(entry => entry.Value is { Enabled: true, Uses.Mail: true }))
        {
            if (!string.Equals(entry.Type, "SmtpRelay", StringComparison.OrdinalIgnoreCase))
            {
                failures.Add(
                    $"platform:integrations:credentials:{name}:uses:mail is set on {Article.Before(entry.Type)}. The platform's mail "
                    + "is sent through an SmtpRelay.");
            }
        }

        // One relay sends every message: two would leave each choosing which.
        if (platform.Integrations.Credentials.Where(entry => entry.Value is { Enabled: true, Uses.Mail: true })
                .Select(entry => entry.Key).ToList() is { Count: > 1 } sending)
        {
            failures.Add(
                $"platform:integrations:credentials: {string.Join(", ", sending)} are each marked uses:mail. One relay "
                + "sends the platform's mail.");
        }

        // One app posts every notification to each chat: two would leave each delivery choosing which of them speaks.
        foreach (var (type, said) in new[] { ("SlackApp", "One Slack app"), ("TeamsBot", "One Teams bot") })
        {
            if (platform.Integrations.Credentials
                    .Where(entry => entry.Value is { Enabled: true, Uses.Notifications: true }
                                    && string.Equals(entry.Value.Type, type, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => entry.Key).ToList() is { Count: > 1 } posting)
            {
                failures.Add(
                    $"platform:integrations:credentials: {string.Join(", ", posting)} are each marked uses:notifications. "
                    + $"{said} posts the platform's notifications.");
            }
        }
    }

    private static void ValidateSecrets(
        PlatformConfig platform,
        IConfiguration configuration,
        List<string> failures)
    {
        foreach (var (name, purpose, because) in PlatformSecrets.Issued(platform))
        {
            if (PlatformSecrets.IsSet(configuration, name))
                continue;

            failures.Add(
                $"{because}, which requires the '{name}' secret ({purpose}). Set it with:{Environment.NewLine}"
                + $"        aspire secret set Parameters:{name} <value>");
        }
    }
}
