namespace Lembos.AppHost.Platform;

/// <summary>The platform's configuration contract: every decision that spans more than one component.</summary>
/// <remarks>
/// Mutable classes with defaults rather than records with required members, because
/// <c>IConfiguration.Get&lt;T&gt;</c> binds by setting properties. A required member it cannot find gives a binder
/// exception that names a type. A default plus validation gives a message that names the key.
/// </remarks>
public sealed class PlatformConfig
{
    public const string SectionName = "platform";

    public UserManagementSection UserManagement { get; set; } = new();

    public DirectorySection Directory { get; set; } = new();

    public IntegrationsSection Integrations { get; set; } = new();

    public WorkflowTriggerSection WorkflowTriggers { get; set; } = new();

    public TranscriptsSection Transcripts { get; set; } = new();

    public AuditSection Audit { get; set; } = new();

    public DriftSection Drift { get; set; } = new();

    public DocumentationSection Documentation { get; set; } = new();

    public McpSection Mcp { get; set; } = new();

    public SampleDataSection SampleData { get; set; } = new();

    /// <summary>Only for the development gateway. Behind an ingress there is nothing for it to do.</summary>
    [AppHostOnly]
    public GatewaySection Gateway { get; set; } = new();

    /// <summary>This host sends it. The chart sets it in Identity's own values instead.</summary>
    [AppHostOnly]
    public IdentitySection Identity { get; set; } = new();

    /// <summary>This host sends it. The chart sets it in the Orchestrator's own values instead.</summary>
    [AppHostOnly]
    public OrchestratorSection Orchestrator { get; set; } = new();
}

/// <summary>The Identity Server's listeners, as far as anything outside it needs to know.</summary>
/// <remarks>
/// In the contract because two places that cannot see each other must agree on the port: the app host declares the
/// listener, and Identity refuses any admin request that did not arrive on it.
/// </remarks>
public sealed class IdentitySection
{
    /// <summary>The port the account-management surface listens on, and the one it checks arrivals against.</summary>
    /// <remarks>
    /// Fixed rather than allocated: the check is one of three guards on the platform's highest-risk endpoints, and
    /// nothing can be configured against a port that changes every run. The gateway gives it no hostname.
    /// </remarks>
    public int InternalPort { get; set; } = 8430;
}

/// <summary>The Orchestrator's listeners, as far as anything outside it needs to know.</summary>
public sealed class OrchestratorSection
{
    /// <summary>
    /// The port the platform's own machines reach the internal schema on, and the one the Orchestrator checks arrivals
    /// against (ADR006, ADR009).
    /// </summary>
    /// <remarks>
    /// Fixed rather than allocated, like <see cref="IdentitySection.InternalPort"/>. The gateway gives it no
    /// hostname, so something that reaches only the published origins cannot reach the internal schema or use a
    /// machine's token there.
    /// </remarks>
    public int InternalPort { get; set; } = 8431;
}

/// <summary>The development gateway: one stable origin per browser-facing service.</summary>
/// <remarks>
/// In the contract because it decides values that several services must agree on as one string: an issuer, a
/// redirect URI, a CORS origin. In the chart the gateway is an Ingress, <see cref="Domain"/> is its zone and
/// <see cref="Hosts"/> is its rule list.
/// </remarks>
public sealed class GatewaySection
{
    /// <summary>Whether the services are published behind the gateway.</summary>
    /// <remarks>
    /// Off addresses every service by the endpoint the host allocated for it. It is the only configuration that needs
    /// no development certificate, and it shows whether a problem is in the routing or in the service behind it.
    /// </remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>The zone the services are published under.</summary>
    /// <remarks>
    /// <c>dev.localhost</c>, because every <c>*.localhost</c> name resolves to the loopback address without a hosts
    /// file, and the ASP.NET Core development certificate carries <c>*.dev.localhost</c>. Another zone loses both.
    /// </remarks>
    public string Domain { get; set; } = "dev.localhost";

    /// <summary>The port the gateway serves HTTP on.</summary>
    /// <remarks>
    /// With <see cref="HttpsPort"/>, the only fixed ports. Everything behind the gateway takes an allocated port, so a
    /// second app host can run beside a developer's own. The integration suite sets both to free ports on the app
    /// host's command line.
    /// </remarks>
    public int HttpPort { get; set; } = 8080;

    /// <summary>The port the gateway serves HTTPS on, and the port every published URL carries.</summary>
    public int HttpsPort { get; set; } = 8433;

    /// <summary>The subdomain each component is published under, keyed by its app-host resource name.</summary>
    /// <remarks>
    /// An entry makes a component public: it gets a route, a hostname and a URL. A component with no entry, or an
    /// empty one, is reachable only through service discovery.
    /// </remarks>
    public Dictionary<string, string> Hosts { get; set; } = new(StringComparer.Ordinal)
    {
        ["identity"] = "identity",
        ["orchestrator"] = "orchestrator",
        ["portal"] = "portal",
        ["mcp"] = "mcp",

        // Not services. A published name fronts one listener, and these are listeners the contract sends
        // no settings to: the mail catcher where every invitation lands, the webhook catcher where the sample's
        // webhook posts, the cloud emulator's console, and the workflow interface where a failed sync is read.
        //
        // The Worker has no entry, and should not. It is reached by nobody — it reaches out. Nor do the internal
        // listeners of Identity and the Orchestrator: only the platform's own machines are served there, and a
        // published name would be a way in from wherever the gateway answers.
        ["mail"] = "mail",
        ["webhooks"] = "webhooks",
        ["floci"] = "floci",
        ["temporal"] = "temporal"
    };

    /// <summary>The fully qualified hostname a component answers on, or null when it is not published.</summary>
    public string? HostName(string component) =>
        Hosts.TryGetValue(component, out var host) && !string.IsNullOrWhiteSpace(host)
            ? $"{host}.{Domain}"
            : null;

    /// <summary>The origin a browser reaches a component on, or null when it is not published.</summary>
    /// <remarks>
    /// Always HTTPS. The HTTP listener exists so that a request on the wrong scheme gets an answer, not so that
    /// anything is addressed over it. An issuer served over plain HTTP would work locally and be rejected everywhere
    /// else.
    /// </remarks>
    public string? PublicOrigin(string component) =>
        HostName(component) is { } host
            ? HttpsPort == 443 ? $"https://{host}" : $"https://{host}:{HttpsPort}"
            : null;
}

/// <summary>How quickly the services start the workflows that committed changes call for (ADR007).</summary>
public sealed class WorkflowTriggerSection
{
    /// <summary>Whether the services start the workflows, rather than only record which ones are due.</summary>
    /// <remarks>
    /// Off means nothing syncs, and only a growing table shows it, so it defaults on. It exists so dispatch can move to
    /// a replica set of the same image without a code change.
    /// </remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>How long a dispatcher waits after a pass that found nothing.</summary>
    /// <remarks>A pass that fills its batch runs again at once, so this is not a throughput limit.</remarks>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many due workflow starts one pass claims.</summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>How long a claimed trigger stays claimed before another dispatcher may take it.</summary>
    /// <remarks>
    /// It is the longest a trigger sits idle after the process holding it dies. So it should be well longer than
    /// starting a workflow takes, and still short.
    /// </remarks>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The ceiling the retry delay doubles up to.</summary>
    /// <remarks>
    /// Capped, because a trigger that silently stopped being retried is worse than one retried every five minutes:
    /// only the second shows up in the attempt histogram.
    /// </remarks>
    public TimeSpan MaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>How long a workflow step's transcript is kept once the step has ended (ADR013).</summary>
public sealed class TranscriptsSection
{
    /// <summary>How long a finished transcript is kept. Zero keeps every one, and registers no sweep.</summary>
    /// <remarks>
    /// Ninety days is long enough to read what an apply did once the incident it caused is noticed, and short enough
    /// that a landing zone's daily plans are not kept for ever.
    /// </remarks>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(90);
}

/// <summary>How long an audit entry is kept once it is recorded (ADR003).</summary>
public sealed class AuditSection
{
    /// <summary>How long an audit entry is kept. Zero keeps every one, and registers no sweep.</summary>
    /// <remarks>
    /// A year, not the ninety days a transcript gets: an entry is evidence of who changed what, and the questions it
    /// answers come later, such as in the annual access review.
    /// </remarks>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(365);

    /// <summary>
    /// How many of each entity's newest entries are kept whatever their age, except for workflows, group executions and
    /// artifacts. Zero keeps none past <see cref="Retention"/>.
    /// </summary>
    public int KeepPerEntity { get; set; } = 100;
}

/// <summary>
/// How often each live component's and resource's instance is checked for drift: what was changed outside Lembos
/// (ADR005).
/// </summary>
public sealed class DriftSection
{
    /// <summary>
    /// How old a placement's latest drift check may be before the sweep checks it again. Zero turns the sweep off; a
    /// person can still ask for a check on the placement's page.
    /// </summary>
    /// <remarks>
    /// Six hours finds a change made by hand on the same working day. Each placement then costs four reads a day of its
    /// cloud account or cluster, and the reads change nothing.
    /// </remarks>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);
}

/// <summary>The AI tools people connect to the platform (ADR009).</summary>
public sealed class McpSection
{
    /// <summary>
    /// The addresses a hosted AI tool returns people to after they sign in, such as
    /// <c>https://claude.ai/api/mcp/auth_callback</c>. Tools on a person's own machine need none.
    /// </summary>
    /// <remarks>
    /// Empty by default: each address is a service outside the organization that a person may let read the platform for
    /// them, so whoever runs the platform names it.
    /// </remarks>
    public List<string> RedirectUris { get; set; } = [];
}

/// <summary>
/// How much of a documentation folder a read takes. A folder over any limit is not read, and the failure names the limit
/// (ADR021).
/// </summary>
/// <remarks>
/// Room for a team's runbooks, design notes and their diagrams, and a bound on what one read sends the Orchestrator and
/// keeps in the transcript store.
/// </remarks>
public sealed class DocumentationSection
{
    /// <summary>How many Markdown pages a folder may hold.</summary>
    public int MaxPages { get; set; } = 500;

    /// <summary>How large one page may be, in megabytes.</summary>
    public int MaxPageMegabytes { get; set; } = 2;

    /// <summary>How large one image may be, in megabytes.</summary>
    public int MaxImageMegabytes { get; set; } = 5;

    /// <summary>How large a folder's pages and images may be together, in megabytes.</summary>
    public int MaxFolderMegabytes { get; set; } = 50;

    /// <summary>
    /// The language the documentation is searched in: a Postgres text search configuration, such as <c>english</c> or
    /// <c>german</c>, which finds a word's other forms, or <c>simple</c>, which finds a word only as it is written, for
    /// documentation in several languages. Changed, every page is indexed again from the store on the next start.
    /// </summary>
    public string SearchLanguage { get; set; } = "english";
}

/// <summary>
/// The Northwind sample: an invented organisation, seeded into an installation to try the platform with.
/// </summary>
/// <remarks>
/// The Orchestrator seeds it once, when it finds none of it. Turning it off afterwards removes nothing.
/// </remarks>
public sealed class SampleDataSection
{
    /// <summary>Whether to seed it. Off unless set, so an installation that says nothing gets an empty catalog.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The cloud it is built in, one at a time: the same environments, slots and workloads in either, on that cloud's
    /// landing zone and modules.
    /// </summary>
    [ClosedSet(AwsCloud, AzureCloud)]
    public string Cloud { get; set; } = AwsCloud;

    /// <summary>
    /// The domain its people and group addresses are at, so their invitations reach somebody. Unset keeps
    /// <c>northwind.example</c>, which receives no mail. A domain that does needs an alias for each: the five people's
    /// mailboxes and the three groups' (docs/platform-configuration.md lists them).
    /// </summary>
    public string? EmailDomain { get; set; }

    /// <summary>
    /// The domain its environments publish their services under: northwind/sandbox's are at
    /// <c>{component}-{slot}.sandbox.northwind.{ingressDomain}</c>. Unset keeps <c>example.com</c>, which reaches nothing.
    /// </summary>
    public string? IngressDomain { get; set; }

    /// <summary>
    /// The port its environments' load balancers are reached on from outside, where it is not HTTP's own 80. A
    /// component's address carries it. Unset is 80.
    /// </summary>
    public int? IngressPort { get; set; }

    public SampleAwsSection Aws { get; set; } = new();

    public SampleAzureSection Azure { get; set; } = new();

    internal const string AwsCloud = "aws";
    internal const string AzureCloud = "azure";
}

/// <summary>Where the sample's AWS environments are built: the local emulator, or a real account.</summary>
public sealed class SampleAwsSection
{
    /// <summary>
    /// A real account to build them in, its twelve digits. Both environments share it, in eu-west-1. Unset uses the
    /// local emulator, which only this host runs. Everything built in a real account is billed.
    /// </summary>
    /// <remarks>
    /// Reached at AWS's own endpoints, as <see cref="RoleArn"/> or as each pod's own identity, so the sample keeps no
    /// secret. The identity needs what the landing zone makes: AdministratorAccess is the short answer.
    /// </remarks>
    public string? AccountId { get; set; }

    /// <summary>
    /// The role it is reached as, which the Orchestrator assumes for each session. Unset uses each pod's own identity:
    /// the Worker builds as its own, and the Orchestrator signs a cluster's token as its own, which then also needs
    /// access to the clusters the Worker builds. A role is one identity for both.
    /// </summary>
    public string? RoleArn { get; set; }
}

/// <summary>Where the sample's Azure environments are built: the local emulator, or a real subscription.</summary>
public sealed class SampleAzureSection
{
    /// <summary>
    /// A real subscription to build them in, as its Overview page shows the id. Both environments share it. Unset uses
    /// the local emulator, which only this host runs. Everything built in a real subscription is billed.
    /// </summary>
    /// <remarks>
    /// Reached as a managed identity, so the sample keeps no secret. The identity needs Contributor and User Access
    /// Administrator on the subscription, which the landing zone's role assignments need. A real subscription also
    /// needs <see cref="Location"/> and <see cref="KubernetesVersion"/>.
    /// </remarks>
    public string? SubscriptionId { get; set; }

    /// <summary>
    /// The region the environments are built in, which must have room for their clusters. Unset uses westeurope, which
    /// suits only the emulator.
    /// </summary>
    public string? Location { get; set; }

    /// <summary>
    /// The Kubernetes version of their clusters, one AKS offers in that region (<c>az aks get-versions</c>). Unset uses
    /// 1.31, which only the emulator still accepts.
    /// </summary>
    public string? KubernetesVersion { get; set; }

    /// <summary>
    /// Their nodes' VM size, where the region does not offer the stage's to this subscription. Unset keeps the stage's.
    /// A trial in germanywestcentral, for one, offers no B-series.
    /// </summary>
    public string? NodeVmSize { get; set; }

    /// <summary>
    /// The client id of the managed identity it is reached as. Unset uses the pod's own. On AKS, the Worker's, which
    /// the Terraform module's <c>worker_identity</c> output gives: the Worker builds as it, and the Orchestrator
    /// signs in as it for the clusters' tokens.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>The identity's tenant. Unset reads it from the pod's workload identity.</summary>
    public string? TenantId { get; set; }
}

public sealed class UserManagementSection
{
    /// <summary>
    /// <c>SelfManaged</c> or <c>DirectorySourced</c>, matching <c>Lembos.Core.Organization.UserManagementMode</c>.
    /// </summary>
    /// <remarks>
    /// Every component that shows, accepts or overwrites a user's details reads this, and they must agree. Otherwise
    /// an edit succeeds and the next sync silently reverts it (ADR010).
    /// <para>
    /// A string rather than the enum, so the app host does not reference the Core assembly for a setting it only
    /// forwards, and so an unknown value is reported against its key rather than thrown by the configuration binder.
    /// </para>
    /// </remarks>
    [ClosedSet(PlatformConfigurationValidator.SelfManaged, PlatformConfigurationValidator.DirectorySourced)]
    public string Mode { get; set; } = "SelfManaged";

    /// <summary>
    /// The built-in role a person starts with: <c>Viewer</c>, <c>Contributor</c>, <c>Maintainer</c>, or <c>None</c>.
    /// </summary>
    [ClosedSet("None", "Viewer", "Contributor", "Maintainer")]
    public string DefaultRole { get; set; } = "Viewer";

    public BootstrapAdminSection BootstrapAdmin { get; set; } = new();

    public SecondFactorSection SecondFactor { get; set; } = new();
}

/// <summary>Who must sign in with more than a password.</summary>
/// <remarks>
/// In the contract although only Identity reads it, because it is the platform's security posture, not a setting of
/// one service. An operator sets it beside the bootstrap administrator in the chart's <c>platform</c> values, and a
/// security review reads it there.
/// </remarks>
public sealed class SecondFactorSection
{
    /// <summary>
    /// Whether an account holding the Administrator role needs an authenticator to sign in with its password.
    /// Unset decides by environment: on, except in Development.
    /// </summary>
    /// <remarks>
    /// Nullable rather than a default of <c>true</c>, because the right answer depends on where the platform runs and
    /// this contract is the same everywhere. Identity decides an unset value from its own environment, and nothing is
    /// sent for it.
    /// </remarks>
    public bool? RequiredForAdministrators { get; set; }
}

public sealed class BootstrapAdminSection
{
    /// <summary>The address Identity seeds its account with and the Orchestrator seeds its principal with.</summary>
    public string Email { get; set; } = "admin@lembos.local";
}

/// <summary>
/// The external directory. Only consulted when <see cref="UserManagementSection.Mode"/> is
/// <c>DirectorySourced</c>.
/// </summary>
public sealed class DirectorySection
{
    /// <summary>
    /// The sign-in entry (<see cref="IntegrationsSection.SignIn"/>) the directory is matched by; its type decides
    /// which directory is read.
    /// </summary>
    /// <remarks>
    /// One value for both, so that the ids the directory lists a person by and the ids their sign-in presents come
    /// from the same provider (ADR010). It is stored on each provisioned account as the login provider, so it must name
    /// an enabled entry whose type has a directory.
    /// </remarks>
    public string Provider { get; set; } = "GitHub";

    /// <summary>
    /// The group whose members are the roster: a GitLab group's full path, an Entra group's object id, an Okta
    /// group's name — or, for GitHub, the organisations, comma-separated.
    /// </summary>
    /// <remarks>
    /// Each written as that provider's sign-in names it, because a sign-in through it is checked against the same
    /// group (ADR010).
    /// </remarks>
    public string? Group { get; set; }

    /// <summary>
    /// The installation credential (<see cref="IntegrationsSection.Credentials"/>) the directory is read with, by
    /// name. Its type follows the provider's:
    /// <list type="bullet">
    /// <item><c>GitHub</c>: a <c>GitHubApp</c> installed in the organisations with read access to members.</item>
    /// <item><c>Entra</c>: an <c>EntraApp</c>, its own registration granted Graph's <c>GroupMember.Read.All</c> and
    /// <c>User.Read.All</c> — not the client people sign in with.</item>
    /// <item><c>GitLab</c>: a <c>GitLabToken</c>, with its instance's <c>url</c>, with <c>read_api</c> on
    /// <see cref="Group"/>.</item>
    /// <item><c>Okta</c>: an <c>OktaToken</c>, with its organisation's <c>url</c>, that can read
    /// <see cref="Group"/>'s users.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A credential rather than secrets of the directory's own, so the Worker that reads the roster holds no secret. It
    /// asks the Orchestrator's broker for a token narrowed to reading members, for each run (ADR018).
    /// </remarks>
    public string? Credential { get; set; }

    /// <summary>
    /// Where in the directory's records a person's address and name are. Each is an ordered list of field paths
    /// (<c>mail</c>, <c>profile.email</c>), and the first one that holds text wins. Empty keeps the directory's own.
    /// </summary>
    public FieldSelectors Attributes { get; set; } = new();

    /// <summary>How often the roster is reconciled.</summary>
    /// <remarks>
    /// Until the next sync, a role or a name changed in the directory is not yet the platform's, and somebody who has
    /// left keeps an account that their sign-in no longer opens. Joiners do not wait for it when their sign-in can show
    /// that they are members (ADR010).
    /// </remarks>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromMinutes(15);

    public DeprovisioningSection Deprovisioning { get; set; } = new();

    /// <summary>
    /// Which directory group confers which built-in role, keyed by the group's identifier — a GitHub team's
    /// slug, a GitLab group's full path, an Entra group's object id, an Okta group's name.
    /// </summary>
    /// <remarks>
    /// In the contract because two components must agree on it. The Worker reads the bindings to know which roles to
    /// give. The Orchestrator needs only to know that <em>something</em> gives them, so it can refuse a role change
    /// that the next sync would revert.
    /// <para>
    /// Empty, the default, leaves roles to administrators in the Portal. The first binding hands that authority to the
    /// directory for everybody, not only for the people the bindings name.
    /// </para>
    /// </remarks>
    public Dictionary<string, string> RoleBindings { get; set; } = [];
}

/// <summary>
/// How far a roster may shrink before the sync stops trusting it (ADR010). Mirrors
/// <c>Lembos.Platform.Worker.Synchronization.DeprovisioningGuardConfig</c>.
/// </summary>
/// <remarks>
/// Duplicated rather than referenced, for the same reason <see cref="UserManagementSection.Mode"/> is a
/// string: the app host forwards these values and never evaluates them. Only the Worker applies them.
/// </remarks>
public sealed class DeprovisioningSection
{
    /// <summary>Below this many known accounts only <see cref="MaxAbsolute"/> applies.</summary>
    /// <remarks>A ratio over a handful of people is noise.</remarks>
    public int MinimumRosterForRatio { get; set; } = 10;

    /// <summary>The largest share of known accounts one run may archive.</summary>
    public double MaxRatio { get; set; } = 0.2;

    /// <summary>The largest number one run may archive, whatever the share.</summary>
    public int MaxAbsolute { get; set; } = 5;
}

public sealed class IntegrationsSection
{
    /// <summary>
    /// The providers people sign in through, keyed by the name accounts are linked by and the sign-in page shows —
    /// <c>platform:integrations:signIn:github:type=GitHub</c>, <c>platform:integrations:signIn:entra:type=Entra</c>.
    /// </summary>
    /// <remarks>
    /// The name is each account's link to the provider, so renaming an entry unlinks everyone who signed in through
    /// it. It also names the entry's two secrets (<see cref="PlatformSecrets.SignIn"/>).
    /// </remarks>
    public Dictionary<string, SignInProvider> SignIn { get; set; } = [];

    /// <summary>
    /// Credentials the installation declares, keyed by name, each with what it may be used for:
    /// <c>platform:integrations:credentials:github:type=GitHubApp</c>.
    /// </summary>
    /// <remarks>
    /// The Orchestrator reconciles each entry on every start, and the Portal shows it read-only. Its secret is held in
    /// the Orchestrator's memory and never written to its database (ADR018). Removing an entry removes the credential
    /// on the next start, unless an execution target still authenticates with it. Then the start fails and names the
    /// target (ADR011).
    /// </remarks>
    public Dictionary<string, InstallationCredential> Credentials { get; set; } = [];

    /// <summary>
    /// The enabled entry called <paramref name="name"/>, matched as Identity matches it: ignoring case.
    /// </summary>
    public KeyValuePair<string, SignInProvider>? FindSignIn(string name) =>
        SignIn.Where(entry => entry.Value.Enabled && string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (KeyValuePair<string, SignInProvider>?)entry)
            .FirstOrDefault();
}

/// <summary>
/// A credential the installation declares: who the platform is to something outside it, and what that may be used for.
/// </summary>
/// <remarks>
/// Strings rather than the Orchestrator's own types, like a sign-in entry's. The app host forwards these, and the
/// Orchestrator checks them when it reconciles the credential, once for the app host and the chart alike.
/// </remarks>
public sealed class InstallationCredential
{
    /// <summary>False keeps the entry and removes the credential, for an override that cannot delete a key.</summary>
    public bool Enabled { get; set; } = true;

    [ClosedSet("HttpsToken", "GitHubApp", "SshKey", "GitLabToken", "OktaToken", "EntraApp",
        "AwsAccessKey", "AwsRole", "AwsAmbient", "KubeConfig", "KubeToken", "KubeClientCertificate", "CloudflareApiToken",
        "AzureServicePrincipal", "AzureAmbient", "GcpServiceAccountKey", "GcpImpersonation", "GcpAmbient", "SlackApp",
        "TeamsBot", "SmtpRelay")]
    public string Type { get; set; } = "HttpsToken";

    /// <summary>
    /// The namespace it is named in. Empty means <c>platform</c>, so the key <c>github</c> is <c>platform/github</c>.
    /// </summary>
    public string? Namespace { get; set; }

    /// <summary>The group that owns it, by name — the built-in Platform group when empty.</summary>
    public string? Owner { get; set; }

    public string? Description { get; set; }

    /// <summary>The HTTPS username, the SSH user, or an AWS access key id.</summary>
    public string? Username { get; set; }

    /// <summary>
    /// A GitHub App's id; the client id of an Entra application, of a Teams bot's Entra app or of an
    /// <c>AzureServicePrincipal</c>; or, for an <c>AzureAmbient</c>, the client id of the managed identity attached to
    /// the Worker. Empty there means the Worker's system-assigned identity.
    /// </summary>
    public string? AppId { get; set; }

    /// <summary>
    /// The Entra tenant of an Entra application, of a Teams bot's app (the one it posts in), of an
    /// <c>AzureServicePrincipal</c>, or of an <c>AzureAmbient</c> identity when the Worker's environment does not say it.
    /// </summary>
    public string? TenantId { get; set; }

    /// <summary>A GitHub Enterprise Server's API, when the app is not on github.com.</summary>
    public string? ApiUrl { get; set; }

    /// <summary>The SSH host key the server must present, as <c>SHA256:…</c>.</summary>
    public string? HostKeyFingerprint { get; set; }

    /// <summary>The role an <c>AwsRole</c> assumes, with the Orchestrator's own identity.</summary>
    public string? RoleArn { get; set; }

    /// <summary>The external id that role's trust policy asks for, if any.</summary>
    public string? ExternalId { get; set; }

    /// <summary>A <c>KubeClientCertificate</c>'s certificate, PEM; its key is the secret.</summary>
    public string? ClientCertificate { get; set; }

    /// <summary>
    /// Where an <c>HttpsToken</c>, a <c>GitLabToken</c> (gitlab.com when empty) or an <c>OktaToken</c> was issued: the
    /// host or instance that its own check asks who it is. For an <c>SmtpRelay</c>, where the relay is:
    /// <c>smtp://host:port</c>, or <c>smtps://host:port</c> for TLS from the first byte.
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    /// How the hop to an <c>SmtpRelay</c> is protected: <c>StartTls</c> (the default; a relay that cannot upgrade is
    /// refused), <c>Tls</c>, or <c>None</c> for a mail catcher beside the platform — never with a login.
    /// </summary>
    [ClosedSet("StartTls", "Tls", "None")]
    public string? Security { get; set; }

    /// <summary>The host an <c>SshKey</c> authenticates to, with its port when not 22.</summary>
    public string? Host { get; set; }

    /// <summary>
    /// For an AWS credential, an <c>AzureServicePrincipal</c>, a <c>GcpServiceAccountKey</c> or a
    /// <c>GcpImpersonation</c>, the emulator called in place of the cloud. Empty for the cloud itself.
    /// </summary>
    public string? EmulatorUrl { get; set; }

    /// <summary>
    /// For an AWS credential, the partition it was issued in — <c>aws</c> (the default), <c>aws-us-gov</c> or
    /// <c>aws-cn</c>. A role's is the one its ARN names. For a Google credential, its universe —
    /// <c>googleapis.com</c> by default. Not an endpoint: each is reached at its vendor's own.
    /// </summary>
    public string? Cloud { get; set; }

    /// <summary>
    /// The Google service account a <c>GcpServiceAccountKey</c> belongs to, or the one a <c>GcpImpersonation</c> acts
    /// as: <c>name@project.iam.gserviceaccount.com</c>.
    /// </summary>
    public string? ServiceAccount { get; set; }

    /// <summary>The Cloudflare account a <c>CloudflareApiToken</c> was issued in: 32 hexadecimal characters.</summary>
    public string? AccountId { get; set; }

    /// <summary>The API server a <c>KubeToken</c> or <c>KubeClientCertificate</c> was issued by.</summary>
    public string? ServerUrl { get; set; }

    /// <summary>That server's CA, base64 PEM, when no public CA signed its certificate.</summary>
    public string? CertificateAuthority { get; set; }

    public InstallationCredentialUses Uses { get; set; } = new();

    /// <summary>
    /// Whether it has a secret for <c>credential-&lt;name&gt;-secret</c> to hold. A role is let in by its trust policy,
    /// an impersonated account by the Orchestrator's own Google identity, and an ambient identity is the worker's own,
    /// so none of them has one. A mail relay has one only with a login.
    /// </summary>
    /// <remarks>
    /// A copy of the domain's <c>CredentialIdentity.HoldsSecretFor</c>, because the app host does not reference the
    /// domain. <c>InstallationCredentialSecretTests</c> holds the two to the same answer for every type, and the chart's
    /// <c>lembos.credentials.holdsSecret</c> helper is a third copy kept by hand.
    /// </remarks>
    public bool HoldsSecret =>
        !SecretlessTypes.Contains(Type)
        && !(string.Equals(Type, "SmtpRelay", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(Username));

    private static readonly HashSet<string> SecretlessTypes =
        new(["AwsRole", "AwsAmbient", "AzureAmbient", "GcpImpersonation", "GcpAmbient"], StringComparer.OrdinalIgnoreCase);
}

/// <summary>What an installation credential may be used for, each with where.</summary>
public sealed class InstallationCredentialUses
{
    /// <summary>
    /// The sources it opens, as URL prefixes keyed by type of source — <c>Git</c> or <c>Oci</c>. The most specific
    /// prefix across every credential wins.
    /// </summary>
    public Dictionary<string, List<string>> SourceAccess { get; set; } = [];

    /// <summary>
    /// Whether the platform's notifications go out through it (ADR019). One <c>SlackApp</c> posts them, and with it
    /// Slack is offered to people and groups. A <c>TeamsBot</c> does the same in Teams. The <c>SmtpRelay</c> that
    /// sends the platform's mail offers them as email. A relay that sends mail but not notifications leaves them to
    /// the chats and the inbox, and still sends account mail.
    /// </summary>
    public bool Notifications { get; set; }

    /// <summary>
    /// Whether the platform's mail is sent through it — an <c>SmtpRelay</c>: notifications, connection codes, and
    /// Identity's invitations, confirmations and password resets. One credential sends it, and with it email is offered
    /// to people and groups (ADR019).
    /// </summary>
    public bool Mail { get; set; }
}

/// <summary>
/// One provider people sign in through: a well-known type, which knows how its issuer is spelled from the settings
/// an operator has to hand, or <c>Generic</c> with the issuer itself.
/// </summary>
/// <remarks>
/// Every type but <c>GitHub</c> is an OpenID Connect provider. GitHub speaks only OAuth, which Identity handles, not
/// the operator.
/// <para>
/// Strings rather than Identity's own types, for the reason <see cref="UserManagementSection.Mode"/> is one: the app
/// host forwards these and never evaluates them. Identity resolves the type and checks what it needs at its own
/// startup, once for the app host and the chart alike.
/// </para>
/// </remarks>
public sealed class SignInProvider
{
    public bool Enabled { get; set; }

    [ClosedSet("Generic", "GitHub", "GitLab", "Entra", "Okta", "Keycloak", "Auth0", "Google")]
    public string Type { get; set; } = "Generic";

    /// <summary>The issuer, exactly as its discovery document states it. <c>Generic</c> only.</summary>
    public string? Issuer { get; set; }

    /// <summary>
    /// GitLab's instance (gitlab.com when unset), Okta's org or authorization server, Keycloak's server, Auth0's
    /// tenant.
    /// </summary>
    public string? Url { get; set; }

    /// <summary>Entra's directory (tenant) id.</summary>
    public string? TenantId { get; set; }

    /// <summary>Keycloak's realm.</summary>
    public string? Realm { get; set; }

    /// <summary>
    /// What the sign-in button says. When unset, the type's own name, or the entry's name for a generic one.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// The claim accounts are linked by, when not the type's own: <c>sub</c>, or <c>oid</c> for Entra.
    /// </summary>
    public string? SubjectClaim { get; set; }

    /// <summary>
    /// Scopes asked for beyond the type's own: <c>openid</c>, <c>profile</c> and <c>email</c> for OpenID Connect.
    /// </summary>
    public List<string> Scopes { get; set; } = [];

    /// <summary>
    /// Takes the provider's address as verified when it sends no <c>email_verified</c>. Off unless the provider
    /// is known to verify addresses itself: an unproven address that matches an existing account hands it over.
    /// </summary>
    public bool TrustsEmailVerification { get; set; }

    /// <summary>
    /// Which claims a person's address and name are read from, each an ordered list whose first present claim wins.
    /// Empty keeps the type's own.
    /// </summary>
    public FieldSelectors Claims { get; set; } = new();
}

/// <summary>
/// Where a person's address and name are read from, as Dex maps claims. Each field has an ordered list of names, and
/// the first one that holds text wins. Each provider and directory has its own lists; a list here replaces its own.
/// </summary>
public sealed class FieldSelectors
{
    public List<string> Email { get; set; } = [];

    public List<string> Name { get; set; } = [];
}
