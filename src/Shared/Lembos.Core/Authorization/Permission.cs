namespace Lembos.Core.Authorization;

/// <summary>
/// A single platform permission, from a closed set: {scope}:{resource}:{action}. Only the static instances below
/// exist, so code that holds a <see cref="Permission"/> holds a valid one. A raw string (a JWT claim, a request body)
/// goes through <see cref="Parse"/> or <see cref="TryParse"/>, which check it against the closed set.
/// </summary>
public sealed record Permission
{
    public string Scope { get; }
    public string Resource { get; }
    public string Action { get; }

    private Permission(string scope, string resource, string action)
    {
        Scope = scope;
        Resource = resource;
        Action = action;
    }

    public override string ToString() => $"{Scope}:{Resource}:{Action}";

    private static Permission From(string value)
    {
        var parts = value.Split(':');
        return new Permission(parts[0], parts[1], parts[2]);
    }

    // ── Catalog ──
    public static readonly Permission CatalogComponentsRead = From(PermissionNames.CatalogComponentsRead);
    public static readonly Permission CatalogComponentsWrite = From(PermissionNames.CatalogComponentsWrite);
    public static readonly Permission CatalogComponentsArchive = From(PermissionNames.CatalogComponentsArchive);

    public static readonly Permission CatalogSystemsRead = From(PermissionNames.CatalogSystemsRead);
    public static readonly Permission CatalogSystemsWrite = From(PermissionNames.CatalogSystemsWrite);
    public static readonly Permission CatalogSystemsArchive = From(PermissionNames.CatalogSystemsArchive);

    public static readonly Permission CatalogDomainsRead = From(PermissionNames.CatalogDomainsRead);
    public static readonly Permission CatalogDomainsWrite = From(PermissionNames.CatalogDomainsWrite);
    public static readonly Permission CatalogDomainsArchive = From(PermissionNames.CatalogDomainsArchive);

    public static readonly Permission CatalogResourcesRead = From(PermissionNames.CatalogResourcesRead);
    public static readonly Permission CatalogResourcesWrite = From(PermissionNames.CatalogResourcesWrite);
    public static readonly Permission CatalogResourcesArchive = From(PermissionNames.CatalogResourcesArchive);

    public static readonly Permission CatalogApisRead = From(PermissionNames.CatalogApisRead);
    public static readonly Permission CatalogApisWrite = From(PermissionNames.CatalogApisWrite);
    public static readonly Permission CatalogApisArchive = From(PermissionNames.CatalogApisArchive);

    /// <summary>
    /// Saying that a repository was pushed to, which reads again the documentation the push touched, whoever owns it.
    /// A permission of its own, because one repository serves several teams and a pipeline's account seldom holds the
    /// write permission and the reach for all of them (ADR006).
    /// </summary>
    public static readonly Permission CatalogDocumentationRefresh = From(PermissionNames.CatalogDocumentationRefresh);

    // ── Delivery ──

    /// <summary>
    /// Releasing a lock on state the platform keeps, whatever work holds it. A permission of its own, because a lock
    /// stops two tools writing one state record. If it is released while work is still running, the next tool writes
    /// beside that work.
    /// </summary>
    public static readonly Permission DeliveryStatesUnlock = From(PermissionNames.DeliveryStatesUnlock);

    public static readonly Permission DeliveryReleasesRead = From(PermissionNames.DeliveryReleasesRead);
    public static readonly Permission DeliveryReleasesWrite = From(PermissionNames.DeliveryReleasesWrite);

    /// <summary>
    /// Holding a subject's releases, and letting them go on again. Separate from <see cref="DeliveryReleasesWrite"/>,
    /// because making a release and deciding when releases may move are different decisions. Approving a release into
    /// an environment is <see cref="AutomationWorkflowsApprove"/>, as approving a plan is (ADR006).
    /// </summary>
    public static readonly Permission DeliveryReleasesPromote = From(PermissionNames.DeliveryReleasesPromote);

    public static readonly Permission DeliveryEnvironmentsRead = From(PermissionNames.DeliveryEnvironmentsRead);
    public static readonly Permission DeliveryEnvironmentsWrite = From(PermissionNames.DeliveryEnvironmentsWrite);
    public static readonly Permission DeliveryEnvironmentsArchive = From(PermissionNames.DeliveryEnvironmentsArchive);
    public static readonly Permission DeliveryPlacementRulesRead = From(PermissionNames.DeliveryPlacementRulesRead);
    public static readonly Permission DeliveryPlacementRulesWrite = From(PermissionNames.DeliveryPlacementRulesWrite);
    public static readonly Permission DeliveryPlacementRulesArchive = From(PermissionNames.DeliveryPlacementRulesArchive);
    public static readonly Permission DeliveryEnvironmentInstancesRead = From(PermissionNames.DeliveryEnvironmentInstancesRead);
    public static readonly Permission DeliveryEnvironmentInstancesWrite = From(PermissionNames.DeliveryEnvironmentInstancesWrite);

    public static readonly Permission DeliveryWorkloadInstancesRead = From(PermissionNames.DeliveryWorkloadInstancesRead);
    public static readonly Permission DeliveryWorkloadInstancesWrite = From(PermissionNames.DeliveryWorkloadInstancesWrite);

    // ── Automation ──
    public static readonly Permission AutomationWorkflowsRead = From(PermissionNames.AutomationWorkflowsRead);
    public static readonly Permission AutomationWorkflowsWrite = From(PermissionNames.AutomationWorkflowsWrite);
    public static readonly Permission AutomationWorkflowsCancel = From(PermissionNames.AutomationWorkflowsCancel);

    /// <summary>
    /// Approving or rejecting work that a policy asks people to approve: a plan, or a release going into an
    /// environment. The policy's scope decides which holders may approve a given piece of work (ADR006). Separate from
    /// <see cref="AutomationWorkflowsWrite"/>, so that a requester does not already hold the authority that the
    /// approval asks of a second person.
    /// </summary>
    public static readonly Permission AutomationWorkflowsApprove = From(PermissionNames.AutomationWorkflowsApprove);

    // ── Infrastructure ──
    public static readonly Permission InfrastructureBlueprintsRead = From(PermissionNames.InfrastructureBlueprintsRead);
    public static readonly Permission InfrastructureBlueprintsWrite = From(PermissionNames.InfrastructureBlueprintsWrite);
    public static readonly Permission InfrastructureBlueprintsArchive = From(PermissionNames.InfrastructureBlueprintsArchive);

    public static readonly Permission InfrastructureArtifactsRead = From(PermissionNames.InfrastructureArtifactsRead);
    public static readonly Permission InfrastructureArtifactsWrite = From(PermissionNames.InfrastructureArtifactsWrite);

    // Held only by Maintainer, deliberately: blocking a build is an operator asserting a fact about an
    // artifact, not agreeing to somebody else's intent.
    /// <summary>
    /// Blocking or unblocking an artifact for deployment. Separate from <see cref="InfrastructureArtifactsWrite"/>, so
    /// that whoever responds to a disclosed CVE can stop a build without being able to register new ones.
    /// </summary>
    public static readonly Permission InfrastructureArtifactsQuarantine = From(PermissionNames.InfrastructureArtifactsQuarantine);

    public static readonly Permission InfrastructureExecutionTargetsRead = From(PermissionNames.InfrastructureExecutionTargetsRead);
    public static readonly Permission InfrastructureExecutionTargetsWrite = From(PermissionNames.InfrastructureExecutionTargetsWrite);
    public static readonly Permission InfrastructureExecutionTargetsArchive = From(PermissionNames.InfrastructureExecutionTargetsArchive);

    public static readonly Permission InfrastructureCredentialsRead = From(PermissionNames.InfrastructureCredentialsRead);

    /// <summary>
    /// Registering, rotating and removing credentials, and saying what each is used for, which decides where a secret
    /// is sent. It never reads one back.
    /// </summary>
    public static readonly Permission InfrastructureCredentialsWrite = From(PermissionNames.InfrastructureCredentialsWrite);

    // ── Governance ──
    public static readonly Permission GovernancePoliciesRead = From(PermissionNames.GovernancePoliciesRead);
    public static readonly Permission GovernancePoliciesWrite = From(PermissionNames.GovernancePoliciesWrite);
    public static readonly Permission GovernancePoliciesArchive = From(PermissionNames.GovernancePoliciesArchive);

    /// <summary>Reading the audit trail: who did what, to which thing, and when.</summary>
    /// <remarks>
    /// A permission of its own, so that an installation can withhold the trail from a role and still let it read
    /// policies. Every default person role holds it.
    /// </remarks>
    public static readonly Permission GovernanceAuditLogRead = From(PermissionNames.GovernanceAuditLogRead);

    // ── Organization ──
    public static readonly Permission OrganizationUsersRead = From(PermissionNames.OrganizationUsersRead);
    public static readonly Permission OrganizationUsersInvite = From(PermissionNames.OrganizationUsersInvite);
    public static readonly Permission OrganizationUsersManage = From(PermissionNames.OrganizationUsersManage);

    // Defined ahead of the service-account management surface that will read it. Nothing grants it yet.
    public static readonly Permission OrganizationServiceAccountsRead =
        From(PermissionNames.OrganizationServiceAccountsRead);
    public static readonly Permission OrganizationServiceAccountsManage =
        From(PermissionNames.OrganizationServiceAccountsManage);

    public static readonly Permission OrganizationNotificationsRead = From(PermissionNames.OrganizationNotificationsRead);
    public static readonly Permission OrganizationNotificationsDeliver = From(PermissionNames.OrganizationNotificationsDeliver);

    public static readonly Permission OrganizationGroupsRead = From(PermissionNames.OrganizationGroupsRead);
    public static readonly Permission OrganizationGroupsWrite = From(PermissionNames.OrganizationGroupsWrite);
    public static readonly Permission OrganizationGroupsManage = From(PermissionNames.OrganizationGroupsManage);

    public static readonly Permission OrganizationRolesRead = From(PermissionNames.OrganizationRolesRead);
    public static readonly Permission OrganizationRolesManage = From(PermissionNames.OrganizationRolesManage);

    // ── Held by the platform's own machines ──

    /// <summary>The permissions of <see cref="InternalPermissionNames"/>, one class per use.</summary>
    /// <remarks>
    /// Nested, so that a declaration such as <c>Permission.Internal.Execution.Logs</c> shows which set it comes from.
    /// </remarks>
    public static class Internal
    {
        /// <inheritdoc cref="InternalPermissionNames.Execution"/>
        public static class Execution
        {
            /// <inheritdoc cref="InternalPermissionNames.Execution.Logs"/>
            public static readonly Permission Logs = From(InternalPermissionNames.Execution.Logs);

            /// <inheritdoc cref="InternalPermissionNames.Execution.TargetSessions"/>
            public static readonly Permission TargetSessions = From(InternalPermissionNames.Execution.TargetSessions);

            /// <inheritdoc cref="InternalPermissionNames.Execution.SourceCredentials"/>
            public static readonly Permission SourceCredentials = From(InternalPermissionNames.Execution.SourceCredentials);

            /// <inheritdoc cref="InternalPermissionNames.Execution.State"/>
            public static readonly Permission State = From(InternalPermissionNames.Execution.State);

            /// <inheritdoc cref="InternalPermissionNames.Execution.Workflows"/>
            public static readonly Permission Workflows = From(InternalPermissionNames.Execution.Workflows);
        }

        /// <inheritdoc cref="InternalPermissionNames.Checks"/>
        public static class Checks
        {
            /// <inheritdoc cref="InternalPermissionNames.Checks.Material"/>
            public static readonly Permission Material = From(InternalPermissionNames.Checks.Material);

            /// <inheritdoc cref="InternalPermissionNames.Checks.Record"/>
            public static readonly Permission Record = From(InternalPermissionNames.Checks.Record);
        }

        /// <inheritdoc cref="InternalPermissionNames.Directory"/>
        public static class Directory
        {
            /// <inheritdoc cref="InternalPermissionNames.Directory.Credential"/>
            public static readonly Permission Credential = From(InternalPermissionNames.Directory.Credential);

            /// <inheritdoc cref="InternalPermissionNames.Directory.People"/>
            public static readonly Permission People = From(InternalPermissionNames.Directory.People);

            /// <inheritdoc cref="InternalPermissionNames.Directory.Reads"/>
            public static readonly Permission Reads = From(InternalPermissionNames.Directory.Reads);

            /// <inheritdoc cref="InternalPermissionNames.Directory.Accounts"/>
            public static readonly Permission Accounts = From(InternalPermissionNames.Directory.Accounts);
        }

        /// <inheritdoc cref="InternalPermissionNames.Notifications"/>
        public static class Notifications
        {
            /// <inheritdoc cref="InternalPermissionNames.Notifications.Send"/>
            public static readonly Permission Send = From(InternalPermissionNames.Notifications.Send);

            /// <inheritdoc cref="InternalPermissionNames.Notifications.ChatCredential"/>
            public static readonly Permission ChatCredential = From(InternalPermissionNames.Notifications.ChatCredential);

            /// <inheritdoc cref="InternalPermissionNames.Notifications.MailRelay"/>
            public static readonly Permission MailRelay = From(InternalPermissionNames.Notifications.MailRelay);

            /// <inheritdoc cref="InternalPermissionNames.Notifications.AccountMail"/>
            public static readonly Permission AccountMail = From(InternalPermissionNames.Notifications.AccountMail);
        }

        /// <inheritdoc cref="InternalPermissionNames.Webhooks"/>
        public static class Webhooks
        {
            /// <inheritdoc cref="InternalPermissionNames.Webhooks.Publish"/>
            public static readonly Permission Publish = From(InternalPermissionNames.Webhooks.Publish);

            /// <inheritdoc cref="InternalPermissionNames.Webhooks.Send"/>
            public static readonly Permission Send = From(InternalPermissionNames.Webhooks.Send);

            /// <inheritdoc cref="InternalPermissionNames.Webhooks.SigningKey"/>
            public static readonly Permission SigningKey = From(InternalPermissionNames.Webhooks.SigningKey);
        }

        /// <inheritdoc cref="InternalPermissionNames.Reconciliation"/>
        public static class Reconciliation
        {
            public static readonly Permission Observe = From(InternalPermissionNames.Reconciliation.Observe);
        }

        /// <inheritdoc cref="InternalPermissionNames.Retention"/>
        public static class Retention
        {
            public static readonly Permission AuditLog = From(InternalPermissionNames.Retention.AuditLog);
            public static readonly Permission Transcripts = From(InternalPermissionNames.Retention.Transcripts);
            public static readonly Permission WebhookDeliveries = From(InternalPermissionNames.Retention.WebhookDeliveries);
            public static readonly Permission DriftChecks = From(InternalPermissionNames.Retention.DriftChecks);
        }

        /// <inheritdoc cref="InternalPermissionNames.Watching"/>
        public static class Watching
        {
            /// <inheritdoc cref="InternalPermissionNames.Watching.Inboxes"/>
            public static readonly Permission Inboxes = From(InternalPermissionNames.Watching.Inboxes);
        }
    }

    private static readonly IReadOnlyList<Permission> PublicPermissions =
    [
        // Catalog
        CatalogComponentsRead, CatalogComponentsWrite, CatalogComponentsArchive,
        CatalogSystemsRead, CatalogSystemsWrite, CatalogSystemsArchive,
        CatalogDomainsRead, CatalogDomainsWrite, CatalogDomainsArchive,
        CatalogResourcesRead, CatalogResourcesWrite, CatalogResourcesArchive,
        CatalogApisRead, CatalogApisWrite, CatalogApisArchive,
        CatalogDocumentationRefresh,
        // Delivery
        DeliveryStatesUnlock,
        DeliveryReleasesRead, DeliveryReleasesWrite, DeliveryReleasesPromote,
        DeliveryEnvironmentsRead, DeliveryEnvironmentsWrite, DeliveryEnvironmentsArchive,
        DeliveryPlacementRulesRead, DeliveryPlacementRulesWrite, DeliveryPlacementRulesArchive,
        DeliveryEnvironmentInstancesRead, DeliveryEnvironmentInstancesWrite,
        DeliveryWorkloadInstancesRead, DeliveryWorkloadInstancesWrite,
        // Automation
        AutomationWorkflowsRead, AutomationWorkflowsWrite, AutomationWorkflowsCancel, AutomationWorkflowsApprove,
        // Infrastructure
        InfrastructureBlueprintsRead, InfrastructureBlueprintsWrite, InfrastructureBlueprintsArchive,
        InfrastructureExecutionTargetsRead, InfrastructureExecutionTargetsWrite, InfrastructureExecutionTargetsArchive,
        InfrastructureCredentialsRead, InfrastructureCredentialsWrite,
        InfrastructureArtifactsRead, InfrastructureArtifactsWrite, InfrastructureArtifactsQuarantine,
        // Governance
        GovernancePoliciesRead, GovernancePoliciesWrite, GovernancePoliciesArchive,
        GovernanceAuditLogRead,
        // Organization
        OrganizationUsersRead, OrganizationUsersInvite, OrganizationUsersManage,
        OrganizationGroupsRead, OrganizationGroupsWrite, OrganizationGroupsManage,
        OrganizationRolesRead, OrganizationRolesManage,
        OrganizationServiceAccountsRead, OrganizationServiceAccountsManage,
        OrganizationNotificationsRead, OrganizationNotificationsDeliver
    ];

    private static readonly IReadOnlyList<Permission> InternalPermissions =
    [
        Internal.Execution.Logs, Internal.Execution.TargetSessions, Internal.Execution.SourceCredentials,
        Internal.Execution.State, Internal.Execution.Workflows,
        Internal.Checks.Material, Internal.Checks.Record,
        Internal.Directory.Credential, Internal.Directory.People, Internal.Directory.Reads, Internal.Directory.Accounts,
        Internal.Notifications.Send, Internal.Notifications.ChatCredential, Internal.Notifications.MailRelay,
        Internal.Notifications.AccountMail,
        Internal.Webhooks.Publish, Internal.Webhooks.Send, Internal.Webhooks.SigningKey,
        Internal.Reconciliation.Observe,
        Internal.Retention.AuditLog, Internal.Retention.Transcripts, Internal.Retention.WebhookDeliveries,
        Internal.Retention.DriftChecks,
        Internal.Watching.Inboxes
    ];

    private static readonly IReadOnlyList<Permission> All = [.. PublicPermissions, .. InternalPermissions];

    /// <summary>
    /// Whether this is one of the platform's own permissions, which no person holds whatever role they are given.
    /// </summary>
    /// <remarks>
    /// A property of the permission, not of the role, because the danger is in the permission. The Orchestrator refuses
    /// to let a person hold a role that grants one, and Identity never puts one in a person's token (ADR006).
    /// </remarks>
    public bool IsInternal => Scope == InternalPermissionNames.Scope;

    /// <remarks>
    /// For callers that hold claim values. It checks the scope, not the closed set, so it needs no list that could fall
    /// behind.
    /// </remarks>
    public static bool IsInternalValue(string value) =>
        value.StartsWith(InternalPermissionNames.Scope + ":", StringComparison.Ordinal);

    /// <summary>Every defined permission, internal ones included.</summary>
    public static IReadOnlyList<Permission> GetAll() => All;

    /// <summary>Every permission a person may hold: the catalog that roles are built from.</summary>
    public static IReadOnlyList<Permission> GetPublic() => PublicPermissions;

    /// <summary>Every permission only the platform's own machines hold.</summary>
    public static IReadOnlyList<Permission> GetInternal() => InternalPermissions;

    public static IReadOnlyDictionary<string, IReadOnlyList<Permission>> GetByScope() =>
        All.GroupBy(p => p.Scope).ToDictionary(g => g.Key, IReadOnlyList<Permission> (g) => [.. g]);

    /// <summary>Fails for any string outside the closed set, not only for one with the wrong shape.</summary>
    public static Permission Parse(string value)
    {
        if (!TryParse(value, out var result))
            throw new FormatException($"'{value}' is not a known permission.");

        return result;
    }

    public static bool TryParse(string value, out Permission result)
    {
        result = null!;

        var parts = value.Split(':');
        if (parts.Length != 3 || !Array.TrueForAll(parts, p => !string.IsNullOrWhiteSpace(p)))
            return false;

        var (scope, resource, action) = (parts[0], parts[1], parts[2]);
        var match = All.FirstOrDefault(p => p.Scope == scope && p.Resource == resource && p.Action == action);
        if (match is null)
            return false;

        result = match;
        return true;
    }

    public static bool IsValid(string value) => TryParse(value, out _);

    public static bool operator ==(Permission? left, string? right) => left?.ToString() == right;
    public static bool operator !=(Permission? left, string? right) => !(left == right);
    public static bool operator ==(string? left, Permission? right) => right == left;
    public static bool operator !=(string? left, Permission? right) => !(right == left);
}
