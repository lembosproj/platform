namespace Lembos.Core.Authorization;

/// <summary>One machine principal the platform ships with, described once.</summary>
/// <param name="Id">
/// Reserved rather than generated, because the account has to exist under one id in both Identity, which issues its
/// token, and the Orchestrator, where <c>ActorId</c> is a real foreign key.
/// </param>
/// <param name="ClientId">The OAuth client it authenticates as. Identity also finds its secret by it.</param>
/// <param name="Roles">Named roles rather than Administrator, so its authority can be reviewed.</param>
/// <param name="RequiresDelegation">
/// True when the account may act only for a person, never alone. It still authenticates with
/// <c>client_credentials</c>, but its token carries no authority until it is exchanged for one that names a subject.
/// </param>
/// <param name="ReachesWholeOrganization">
/// Whether a new installation lets it reach every group (ADR006). Applied only when the account is first seeded, so an
/// operator who narrows it is not overruled on the next start.
/// </param>
public sealed record BuiltInServiceAccount(
    Guid Id,
    string ClientId,
    string Name,
    string Description,
    IReadOnlyList<string> Roles,
    bool RequiresDelegation = false,
    bool ReachesWholeOrganization = false);

/// <summary>The machine principals the platform ships with, defined here and nowhere else.</summary>
/// <remarks>
/// Both services read this one definition: Identity registers each as an OAuth client and seeds the account, and the
/// Orchestrator seeds the matching principal. Only the secret is in configuration, because it is the only thing a
/// deployment decides. The ids are in the same low range as the built-in administrator's, so they never collide with
/// a generated one.
/// </remarks>
public static class BuiltInServiceAccounts
{
    public static readonly BuiltInServiceAccount DriftReconciler = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000003"),
        ClientId: "drift-reconciler",
        Name: "Drift Reconciler",
        Description: "Checks each live placement for drift on a schedule, so its owners hear of what was changed by hand.",
        Roles: [BuiltInRoles.ReconcilerName],
        ReachesWholeOrganization: true);

    public static readonly BuiltInServiceAccount DirectorySynchronizer = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000004"),
        ClientId: "directory-synchronizer",
        Name: "Directory Synchronizer",
        Description: "Mirrors the external directory into the platform's principals.",
        Roles: [BuiltInRoles.ProvisionerName]);

    /// <summary>
    /// Does the work at resource and environment instances. The only principal that can turn a stored credential into
    /// a usable one.
    /// </summary>
    /// <remarks>
    /// Not <see cref="DirectorySynchronizer"/>, whose Provisioner role must not reach a cloud account. Not
    /// <see cref="AgentRunner"/>, which needs a person behind it, and a provision triggered by a published environment
    /// has none.
    /// </remarks>
    public static readonly BuiltInServiceAccount ExecutionAgent = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000006"),
        ClientId: "execution-agent",
        Name: "Execution Agent",
        Description: "Runs work against the accounts the platform is connected to.",
        Roles: [BuiltInRoles.ExecutorName],
        ReachesWholeOrganization: true);

    public static readonly BuiltInServiceAccount AgentRunner = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000005"),
        ClientId: "agent-runner",
        Name: "AI Agent Runner",
        Description: "Runs AI agents, and only ever on behalf of the person who asked.",
        // Reads only, whatever the person may change (ADR006).
        Roles: [BuiltInRoles.ViewerName],
        RequiresDelegation: true,
        // Delegation intersects its reach with the person's (ADR006), so with none of its own it could act for
        // nobody; reaching everything leaves the person's reach as the whole answer.
        ReachesWholeOrganization: true);

    /// <summary>
    /// Follows what changes, so the Portal's pages keep up without asking. The one identity the Portal holds.
    /// </summary>
    /// <remarks>
    /// A subscription opened as the person would hold one request open per circuit per thing on screen, so each pod
    /// opens one stream per key as this account. An announcement is only an id, a type and a version, and every read it
    /// causes is still made as the person (ADR013). It reads every type and every inbox (ADR019), and the person's own
    /// permissions decide what their page may register for. It reaches no group, because it never reads anything
    /// itself.
    /// </remarks>
    public static readonly BuiltInServiceAccount PortalWatcher = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000007"),
        ClientId: "portal-watcher",
        Name: "Portal Watcher",
        Description: "Follows what changes, so the Portal's pages keep up without asking.",
        Roles: [BuiltInRoles.WatcherName]);

    /// <summary>
    /// Sends the notifications owed beyond the inbox, and the codes that prove a new destination answers (ADR019).
    /// </summary>
    /// <remarks>
    /// An account of its own, because sending mail is a different authority from running work or syncing people. It
    /// reaches no group, because it sends only what the Orchestrator owed, read by id.
    /// </remarks>
    public static readonly BuiltInServiceAccount Notifier = new(
        Id: Guid.Parse("00000000-0000-0000-0000-000000000008"),
        ClientId: "notifier",
        Name: "Notifier",
        Description: "Sends the notifications owed beyond the inbox.",
        Roles: [BuiltInRoles.NotifierName]);

    public static IReadOnlyList<BuiltInServiceAccount> All =>
        [DriftReconciler, DirectorySynchronizer, ExecutionAgent, AgentRunner, PortalWatcher, Notifier];

    /// <summary>The account a client id belongs to, or null when it is not one of these.</summary>
    public static BuiltInServiceAccount? ForClient(string clientId) =>
        All.FirstOrDefault(account =>
            string.Equals(account.ClientId, clientId, StringComparison.Ordinal));

    /// <summary>
    /// Whether a token naming <paramref name="id"/> as its subject is an internal caller: one of the platform's own
    /// machines, acting for itself.
    /// </summary>
    /// <remarks>
    /// Such a token is served only on the Orchestrator's internal listener, and nothing else is served there (ADR006).
    /// <see cref="AgentRunner"/> is not one: its exchanged token names the person, and is served where they are.
    /// </remarks>
    public static bool IsInternal(Guid id) =>
        All.Any(account => account.Id == id && !account.RequiresDelegation);

    /// <summary>Whether <paramref name="id"/> is one of these, or the platform's own principal.</summary>
    /// <remarks>
    /// A declared account is reconciled from this file on every start and its credential is in configuration, so
    /// nothing at runtime may rename it, change its roles, archive it or rotate its secret. An account a team created
    /// allows all of these.
    /// </remarks>
    public static bool Declares(Guid id) =>
        id == PlatformPrincipal.Id || All.Any(account => account.Id == id);
}
