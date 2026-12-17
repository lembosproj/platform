using Lembos.Core.Activity;

namespace Lembos.Core.Authorization;

/// <summary>
/// The permission that lets a principal be told about an entity type's changes: the one that lets them read it.
/// </summary>
/// <remarks>
/// One table, so that deciding what a subscriber of the entity-activity subscription (ADR013) may receive is a lookup
/// by the type each announcement names, not a query. The Portal uses the same table to refuse a page's registration
/// for a type the person cannot read.
/// <para>
/// The type strings are the Orchestrator's kebab-case vocabulary (<c>IDomainEvent.EntityType</c>, the
/// <c>*EntityTypes</c> catalogues), written here because this assembly cannot reference the Domain. A test in the
/// Orchestrator checks that every catalogued type has an entry.
/// </para>
/// <para>
/// An instance spec is read under its subject's permission, but here a resource's spec reaches only a reader of
/// components, because each type has one permission.
/// </para>
/// </remarks>
public static class EntityReadPermissions
{
    private static readonly IReadOnlyDictionary<string, string> ByType =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Catalog
            ["business-domain"] = PermissionNames.CatalogDomainsRead,
            ["software-system"] = PermissionNames.CatalogSystemsRead,
            ["component"] = PermissionNames.CatalogComponentsRead,
            ["api"] = PermissionNames.CatalogApisRead,
            ["resource"] = PermissionNames.CatalogResourcesRead,

            // An entity's documentation is read under the entity's own permission. Announced under the components', the
            // type most documentation is about: an announcement says only that something moved, and what moved is read
            // as its entity is.
            ["documentation"] = PermissionNames.CatalogComponentsRead,

            // Delivery
            ["environment"] = PermissionNames.DeliveryEnvironmentsRead,
            ["environment-version"] = PermissionNames.DeliveryEnvironmentsRead,
            ["environment-instance"] = PermissionNames.DeliveryEnvironmentInstancesRead,
            ["placement-rule"] = PermissionNames.DeliveryPlacementRulesRead,
            ["workload-instance"] = PermissionNames.DeliveryWorkloadInstancesRead,
            ["state-file"] = PermissionNames.AutomationWorkflowsRead,
            ["release"] = PermissionNames.DeliveryReleasesRead,
            ["instance-spec"] = PermissionNames.CatalogComponentsRead,
            ["instance-spec-version"] = PermissionNames.CatalogComponentsRead,

            // Governance
            ["policy"] = PermissionNames.GovernancePoliciesRead,
            ["audit-log"] = PermissionNames.GovernanceAuditLogRead,

            // Infrastructure
            ["blueprint"] = PermissionNames.InfrastructureBlueprintsRead,
            ["blueprint-version"] = PermissionNames.InfrastructureBlueprintsRead,
            ["execution-target"] = PermissionNames.InfrastructureExecutionTargetsRead,
            ["credential"] = PermissionNames.InfrastructureCredentialsRead,
            ["artifact"] = PermissionNames.InfrastructureArtifactsRead,
            ["source-interface"] = PermissionNames.InfrastructureBlueprintsRead,

            // Automation's workflows — read under their subject's permission. Announced under the broadest of the subjects a check
            // reaches: an announcement says only that something moved, and what moved is read as its subject is.
            ["workflow"] = PermissionNames.InfrastructureBlueprintsRead,
            ["group-execution"] = PermissionNames.InfrastructureBlueprintsRead,

            // Organization
            ["user"] = PermissionNames.OrganizationUsersRead,
            ["group"] = PermissionNames.OrganizationGroupsRead,
            ["role"] = PermissionNames.OrganizationRolesRead,
            ["service-account"] = PermissionNames.OrganizationServiceAccountsRead,
            // Never announced on an entity topic — a change to one is announced as its recipient's inbox's — but
            // catalogued, so named.
            ["notification"] = PermissionNames.OrganizationNotificationsRead,
            // Anybody's inbox, by its person's id: the Portal's watcher's alone, which carries every bell (ADR019).
            [InboxActivity.Type] = InternalPermissionNames.Watching.Inboxes,
            // Both read on the notification settings of the group they belong to, beside its members.
            ["notification-destination"] = PermissionNames.OrganizationGroupsRead,
            ["notification-delivery"] = PermissionNames.OrganizationGroupsRead,

            // Automation's webhooks — a group's, read beside its members as its notification destinations are.
            ["webhook"] = PermissionNames.OrganizationGroupsRead,
            ["webhook-delivery"] = PermissionNames.OrganizationGroupsRead
        };

    /// <summary>Every entity type with a read permission — the types that can be announced at all.</summary>
    public static IReadOnlyCollection<string> Types => ByType.Keys.ToList();

    /// <summary>
    /// The permission that reads <paramref name="entityType"/>, or null for a type nothing announces.
    /// </summary>
    public static string? For(string entityType) => ByType.GetValueOrDefault(entityType);

    /// <summary>The entity types a principal holding <paramref name="permissions"/> may be told about.</summary>
    /// <remarks>
    /// Computed once when a subscription opens. A permission granted after that reaches the subscriber on their next
    /// subscription, which is when a new token would reach them too.
    /// </remarks>
    public static IReadOnlySet<string> ReadableWith(IEnumerable<string> permissions)
    {
        var held = permissions.ToHashSet(StringComparer.Ordinal);

        return ByType
            .Where(entry => held.Contains(entry.Value))
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);
    }
}
