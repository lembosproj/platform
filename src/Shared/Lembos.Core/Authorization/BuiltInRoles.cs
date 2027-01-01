namespace Lembos.Core.Authorization;

/// <summary>One role the platform ships with, described once.</summary>
/// <param name="Id">
/// Reserved rather than generated, because the role has to exist under one id in both Identity, which issues its
/// permission claims, and the Orchestrator, which assigns it to users.
/// </param>
/// <param name="IsAdministrator">
/// Whether holding it also carries the <c>admin</c> claim. True for exactly one of these.
/// </param>
public sealed record BuiltInRole(
    Guid Id,
    string Name,
    string Description,
    IReadOnlyList<Permission> Permissions,
    bool IsAdministrator = false)
{
    /// <summary>
    /// True when it grants an internal permission, which only a service account may hold. Derived from the
    /// permissions, as the Orchestrator's own role derives it, so it cannot disagree with them.
    /// </summary>
    public bool IsMachineOnly => Permissions.Any(permission => permission.IsInternal);
}

/// <summary>The roles the platform ships with, defined here and nowhere else.</summary>
/// <remarks>
/// Both services read this one definition, as with <see cref="BuiltInServiceAccounts"/>. Identity seeds each as an
/// ASP.NET Identity role that carries its permissions as claims, and the Orchestrator seeds the matching aggregate.
/// </remarks>
public static class BuiltInRoles
{
    public static readonly Guid ContributorId = Guid.Parse("00000000-0000-0000-0000-000000000100");
    public const string ContributorName = "Contributor";
    public static readonly Guid MaintainerId = Guid.Parse("00000000-0000-0000-0000-000000000200");
    public const string MaintainerName = "Maintainer";
    public static readonly Guid AdministratorId = Guid.Parse("00000000-0000-0000-0000-000000000300");
    public const string AdministratorName = "Administrator";

    public static readonly Guid ViewerId = Guid.Parse("00000000-0000-0000-0000-000000000700");
    public const string ViewerName = "Viewer";

    public static readonly Guid ProvisionerId = Guid.Parse("00000000-0000-0000-0000-000000000400");
    public const string ProvisionerName = "Provisioner";

    public static readonly Guid ReconcilerId = Guid.Parse("00000000-0000-0000-0000-000000000500");
    public const string ReconcilerName = "Reconciler";

    public static readonly Guid ExecutorId = Guid.Parse("00000000-0000-0000-0000-000000000600");
    public const string ExecutorName = "Executor";

    public static readonly Guid NotifierId = Guid.Parse("00000000-0000-0000-0000-000000000800");
    public const string NotifierName = "Notifier";

    public static readonly Guid WatcherId = Guid.Parse("00000000-0000-0000-0000-000000000900");
    public const string WatcherName = "Watcher";

    /// <remarks>
    /// Reads everything except the service-account list, because building and shipping touches every module, and a
    /// missing read returns null rather than refusing, so a page would show existing things as absent. Service accounts
    /// stay out because a Contributor never configures one.
    /// </remarks>
    public static IReadOnlyList<Permission> ContributorPermissions =>
    [
        // Catalog — full access to each entity; a push is for a pipeline to tell
        Permission.CatalogComponentsRead,
        Permission.CatalogComponentsWrite,
        Permission.CatalogComponentsArchive,
        Permission.CatalogSystemsRead,
        Permission.CatalogSystemsWrite,
        Permission.CatalogSystemsArchive,
        Permission.CatalogDomainsRead,
        Permission.CatalogDomainsWrite,
        Permission.CatalogDomainsArchive,
        Permission.CatalogResourcesRead,
        Permission.CatalogResourcesWrite,
        Permission.CatalogResourcesArchive,
        Permission.CatalogApisRead,
        Permission.CatalogApisWrite,
        Permission.CatalogApisArchive,
        // Automation — workflows: reading them, starting work at an instance, and cancelling it
        Permission.AutomationWorkflowsRead,
        Permission.AutomationWorkflowsWrite,
        Permission.AutomationWorkflowsCancel,
        // Delivery — releases: making one, and holding a subject's releases or letting them go on. Agreeing to one
        // takes the approve permission, which a Contributor does not hold, so the people a policy asks to agree are
        // others than those who ship (ADR006).
        Permission.DeliveryReleasesRead,
        Permission.DeliveryReleasesWrite,
        Permission.DeliveryReleasesPromote,
        // Delivery — read only: where things may go and where they are
        Permission.DeliveryEnvironmentsRead,
        Permission.DeliveryPlacementRulesRead,
        Permission.DeliveryEnvironmentInstancesRead,
        Permission.DeliveryWorkloadInstancesRead,
        // Infrastructure — read only
        Permission.InfrastructureBlueprintsRead,
        Permission.InfrastructureArtifactsRead,
        Permission.InfrastructureExecutionTargetsRead,
        Permission.InfrastructureCredentialsRead,
        // Governance — read only: the policies a release is gated by, and the trail of who changed what
        Permission.GovernancePoliciesRead,
        Permission.GovernanceAuditLogRead,
        // Organization — read only, service accounts excepted
        Permission.OrganizationUsersRead,
        Permission.OrganizationGroupsRead,
        Permission.OrganizationRolesRead,
        // Their own inbox
        Permission.OrganizationNotificationsRead
    ];

    public static IReadOnlyList<Permission> MaintainerPermissions =>
    [
        // Infrastructure — full access
        Permission.InfrastructureBlueprintsRead,
        Permission.InfrastructureBlueprintsWrite,
        Permission.InfrastructureBlueprintsArchive,
        Permission.InfrastructureExecutionTargetsRead,
        Permission.InfrastructureExecutionTargetsWrite,
        Permission.InfrastructureExecutionTargetsArchive,
        Permission.InfrastructureCredentialsRead,
        Permission.InfrastructureCredentialsWrite,
        Permission.InfrastructureArtifactsRead,
        Permission.InfrastructureArtifactsWrite,
        Permission.InfrastructureArtifactsQuarantine,
        // Delivery — environments full access, and what an environment is made of and holds. The placement
        // rules are the environment's admission (ADR006), written by the team that runs it; the instances
        // and workload instances are what its page shows, and a role that could edit an environment but not
        // see its slots rendered that page with gaps rather than refusals.
        Permission.DeliveryEnvironmentsRead,
        Permission.DeliveryEnvironmentsWrite,
        Permission.DeliveryEnvironmentsArchive,
        Permission.DeliveryPlacementRulesRead,
        Permission.DeliveryPlacementRulesWrite,
        Permission.DeliveryPlacementRulesArchive,
        Permission.DeliveryEnvironmentInstancesRead,
        Permission.DeliveryWorkloadInstancesRead,
        // Governance — full access, and the trail
        Permission.GovernancePoliciesRead,
        Permission.GovernancePoliciesWrite,
        Permission.GovernancePoliciesArchive,
        Permission.GovernanceAuditLogRead,
        // Catalog — read only, and asking for documentation to be read again after a push: the role a CI system's
        // service account is given
        Permission.CatalogComponentsRead,
        Permission.CatalogSystemsRead,
        Permission.CatalogDomainsRead,
        Permission.CatalogResourcesRead,
        Permission.CatalogApisRead,
        Permission.CatalogDocumentationRefresh,
        // Automation — workflows read, plus the approve permission: agreeing to a plan or a release where a policy
        // asks people of its scope to. Deliberately without Write: a Maintainer approves other people's work rather
        // than requesting their own.
        Permission.AutomationWorkflowsRead,
        Permission.AutomationWorkflowsApprove,
        // Delivery — releases: holding a subject's releases or letting them go on, without making one
        Permission.DeliveryReleasesRead,
        Permission.DeliveryReleasesPromote,
        // Organization — read only. Service accounts included: a Maintainer approving other people's
        // work needs to be able to see which machines can act, and on whose behalf.
        Permission.OrganizationUsersRead,
        Permission.OrganizationGroupsRead,
        Permission.OrganizationRolesRead,
        Permission.OrganizationServiceAccountsRead,
        // Their own inbox
        Permission.OrganizationNotificationsRead
    ];

    /// <summary>
    /// What the Drift Reconciler may do: see what is running, record what it observed, and ask for the drift checks
    /// that its sweep finds due (ADR005).
    /// </summary>
    /// <remarks>
    /// It cannot write desired state. Drift is <c>Desired != Observed</c>, so a reconciler that could write desired
    /// state could hide any drift it found by moving the target.
    /// </remarks>
    public static IReadOnlyList<Permission> ReconcilerPermissions =>
    [
        Permission.DeliveryWorkloadInstancesRead,
        Permission.Internal.Reconciliation.Observe,

        // Reading the environment a workload instance belongs to, which its own record references rather
        // than contains.
        Permission.DeliveryEnvironmentsRead
    ];

    /// <summary>
    /// What the Notifier may do: read a notification owed to a destination, send it and record the result, and issue
    /// the code that proves a new destination answers (ADR019). It also sends what a group's webhooks are owed (ADR020)
    /// and the account email that Identity owes.
    /// </summary>
    /// <remarks>
    /// It reads nothing else, because what it owes holds everything a message needs. A sender that could read the
    /// estate could be asked to send it anywhere.
    /// </remarks>
    public static IReadOnlyList<Permission> NotifierPermissions =>
    [
        Permission.Internal.Notifications.Send,
        Permission.Internal.Notifications.AccountMail,
        // The Slack app's token or the Teams bot's, and the relay's login, each asked for inside the send that presents
        // it — and nothing else a credential could be issued for.
        Permission.Internal.Notifications.ChatCredential,
        Permission.Internal.Notifications.MailRelay,
        // What a group's webhook is owed, its test event, and the key it is signed with (ADR020).
        Permission.Internal.Webhooks.Send,
        Permission.Internal.Webhooks.SigningKey,
        // The deliveries sweep, on this account's queue beside the sends it ages out.
        Permission.Internal.Retention.WebhookDeliveries
    ];

    /// <summary>What the Portal's watcher follows: every read a person may hold, and every inbox.</summary>
    /// <remarks>
    /// The Viewer's reads, so that every announcement reaches the pod, where each person's own permissions decide what
    /// their pages may register for. Every inbox, so that one stream per pod carries every bell (ADR019).
    /// </remarks>
    public static IReadOnlyList<Permission> WatcherPermissions =>
        [.. ViewerPermissions, Permission.Internal.Watching.Inboxes];

    /// <summary>What the Execution Agent needs to do a workflow's work, and nothing else.</summary>
    /// <remarks>
    /// The one role that holds <see cref="Permission.Internal.Execution.TargetSessions"/>. It reaches cloud accounts
    /// and cannot touch principals, the opposite of <see cref="ProvisionerPermissions"/>.
    /// <para>
    /// Everything here is a read or a write to the workflow it is doing, apart from the retention sweeps it runs. It
    /// cannot publish a blueprint, edit an environment or register a target, because an agent that could change the
    /// estate it provisions into could widen its own reach.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<Permission> ExecutorPermissions =>
    [
        // The blueprint version a group builds with, and the coordinates to fetch its module or chart from.
        Permission.InfrastructureBlueprintsRead,

        // The environment, and the account its work reaches.
        Permission.DeliveryEnvironmentsRead,
        Permission.InfrastructureExecutionTargetsRead,

        // A session in the account a group's step targets — a usable secret, audited on every exercise.
        Permission.Internal.Execution.TargetSessions,

        // Access to the state the platform keeps for an instance, handed to a step's tool for that step alone.
        Permission.Internal.Execution.State,

        // Reading the workflow it works on, and what its levels stand as, and publishing each step's live log. Without
        // the levels' read a landing zone would be built and the cluster it produced would reach nothing that reads
        // environment.outputs.*.
        Permission.AutomationWorkflowsRead,
        Permission.DeliveryEnvironmentInstancesRead,
        Permission.Internal.Execution.Logs,

        // Moving the steps of the workflows it runs — a connection check's today — through what each step did.
        Permission.Internal.Execution.Workflows,

        // Recording what a connection check found — about a credential, a target, a version's artifact, a directory.
        // Observations rather than edits: a write would let the agent register a target or publish the version it had
        // just checked. The material a check tries is a usable secret of its own.
        Permission.Internal.Checks.Material,
        Permission.Internal.Checks.Record,
        Permission.Internal.Directory.Reads,

        // Fetching a module or chart from a private repository — a usable secret, audited the same way. Read beside it, because
        // recording what a check of a credential found answers with the credential — what it opens and how that went,
        // never its secret.
        Permission.Internal.Execution.SourceCredentials,
        Permission.InfrastructureCredentialsRead,

        // ── What a deploy of a component reads, and of a resource does not ──
        //
        // A component's deploy is pointed at the component rather than a blueprint version, so it has to resolve the
        // chart through the component and the image through the artifact the release named. Both are reads
        // of what is being deployed, and neither lets the agent change any of it.
        //
        // Worth granting before the executor needs them rather than with it: a missing read does not fail
        // as a refusal, it returns null under authorization — so the step refuses itself with "that
        // component no longer exists" about a component that is plainly there.
        Permission.CatalogComponentsRead,
        Permission.InfrastructureArtifactsRead,

        // What a resource's work is named by. A chart names its release after what it installs, and a module
        // answers resource.*, so work that builds a resource has to be able to read its name — the
        // same read a deploy makes of its component (ADR012).
        Permission.CatalogResourcesRead,

        // The audit, transcript and drift check sweeps, which run on this account's queue (ADR003, ADR005). Each
        // removes only what the Orchestrator's own rule has made due, and the audit sweep's batches each leave an entry
        // saying so.
        Permission.Internal.Retention.AuditLog,
        Permission.Internal.Retention.Transcripts,
        Permission.Internal.Retention.DriftChecks
    ];

    /// <summary>What the Directory Synchronizer needs to onboard and deprovision, and nothing else.</summary>
    /// <remarks>
    /// A named role rather than Administrator, so that what the platform's background work may do is a short list to
    /// review. No person holds it: a person who creates and retires principals is an administrator.
    /// </remarks>
    public static IReadOnlyList<Permission> ProvisionerPermissions =>
    [
        // Onboarding: register the User a directory member maps to and keep its details current, record their first
        // sign-in, and their departure. Never an administrator's edits to a person — those are public, and a person's.
        Permission.OrganizationUsersRead,
        Permission.Internal.Directory.People,
        // Deprovisioning reads the roster before it archives anyone.
        Permission.OrganizationGroupsRead,
        Permission.OrganizationRolesRead,
        // The other half of onboarding: the account a person actually signs in with.
        Permission.Internal.Directory.Accounts,
        // Reading the directory: a token for it from the broker, and how the read went recorded on its credential.
        Permission.Internal.Directory.Credential,
        Permission.Internal.Directory.Reads
    ];

    /// <summary>Every read a person may hold, and nothing else.</summary>
    /// <remarks>
    /// Derived rather than listed, so a new read permission belongs to it at once. The Portal's watcher holds these
    /// reads, and a missing one would silently stop that type's pages from keeping up (ADR013).
    /// </remarks>
    public static IReadOnlyList<Permission> ViewerPermissions =>
        [.. Permission.GetPublic().Where(permission => permission.Action == "read")];

    /// <summary>Everything a person may hold.</summary>
    /// <remarks>
    /// Not <see cref="Permission.GetAll"/>, so no administrator holds a permission that gives a usable secret or
    /// creates sign-in accounts. An administrator who needs what a credential reaches starts a workflow. The Execution
    /// Agent does its work, and the audit trail attributes it to both.
    /// </remarks>
    public static IReadOnlyList<Permission> AdministratorPermissions => Permission.GetPublic();

    // ── The roles themselves ──
    //
    // Assembled from the members above rather than restating them, so the permission lists stay where they
    // are documented and this is only the assembly.

    public static readonly BuiltInRole Contributor = new(
        ContributorId, ContributorName,
        "Builds and ships software. Full authority over the catalogue, configuration, workflows and releases; reads everything else but service accounts.",
        ContributorPermissions);

    public static readonly BuiltInRole Maintainer = new(
        MaintainerId, MaintainerName,
        "Runs the platform others build on. Owns infrastructure, environments and policy; approves and promotes rather than authoring.",
        MaintainerPermissions);

    public static readonly BuiltInRole Viewer = new(
        ViewerId, ViewerName,
        "Reads everything a person may read and changes nothing, for anybody who should see without touching.",
        ViewerPermissions);

    public static readonly BuiltInRole Administrator = new(
        AdministratorId, AdministratorName,
        "Everything a person can do on the platform. The permissions only a machine holds are not among them.",
        AdministratorPermissions,
        IsAdministrator: true);

    public static readonly BuiltInRole Provisioner = new(
        ProvisionerId, ProvisionerName,
        "The platform's own provisioning authority: creates and retires principals. Held by the Directory Synchronizer, never by a person.",
        ProvisionerPermissions);

    public static readonly BuiltInRole Reconciler = new(
        ReconcilerId, ReconcilerName,
        "The platform's own convergence authority: sees what is running and records what it observed. Held by the Drift Reconciler, never by a person.",
        ReconcilerPermissions);

    public static readonly BuiltInRole Executor = new(
        ExecutorId, ExecutorName,
        "The platform's own execution authority: does a workflow's work in connected accounts. Held by the Execution Agent, never by a person.",
        ExecutorPermissions);

    public static readonly BuiltInRole Notifier = new(
        NotifierId, NotifierName,
        "The platform's own sending authority: sends what notifications, account mail and webhooks are owed and says how it went. Held by the Notifier, never by a person.",
        NotifierPermissions);

    public static readonly BuiltInRole Watcher = new(
        WatcherId, WatcherName,
        "What the Portal follows to keep its pages current: every read, and every inbox. Held by the Portal Watcher, never by a person.",
        WatcherPermissions);

    /// <summary>
    /// Every built-in role, in the order a reader meets them: the three a person holds, the administrator, then
    /// the five only machines hold.
    /// </summary>
    public static IReadOnlyList<BuiltInRole> All =>
        [Contributor, Maintainer, Viewer, Administrator, Provisioner, Reconciler, Executor, Notifier, Watcher];
}
