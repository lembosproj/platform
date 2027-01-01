namespace Lembos.Core.Authorization;

/// <summary>
/// The closed permission set as compile-time constants, because an attribute argument must be a constant and the
/// <see cref="Permission"/> instances cannot appear in one. Each value is written once, here, and every instance is
/// built from its constant.
/// <para>
/// A top-level type, not nested in <see cref="Permission"/>, because a contract with its own member called
/// <c>Permission</c> (such as <c>AddRolePermissionCommand</c>) would hide the nested type.
/// </para>
/// </summary>
public static class PermissionNames
{
    // ── Catalog ──
    public const string CatalogComponentsRead = "catalog:components:read";
    public const string CatalogComponentsWrite = "catalog:components:write";
    public const string CatalogComponentsArchive = "catalog:components:archive";
    public const string CatalogSystemsRead = "catalog:systems:read";
    public const string CatalogSystemsWrite = "catalog:systems:write";
    public const string CatalogSystemsArchive = "catalog:systems:archive";
    public const string CatalogDomainsRead = "catalog:domains:read";
    public const string CatalogDomainsWrite = "catalog:domains:write";
    public const string CatalogDomainsArchive = "catalog:domains:archive";
    public const string CatalogResourcesRead = "catalog:resources:read";
    public const string CatalogResourcesWrite = "catalog:resources:write";
    public const string CatalogResourcesArchive = "catalog:resources:archive";
    public const string CatalogApisRead = "catalog:apis:read";
    public const string CatalogApisWrite = "catalog:apis:write";
    public const string CatalogApisArchive = "catalog:apis:archive";
    public const string CatalogDocumentationRefresh = "catalog:documentation:refresh";
    // ── Delivery ──
    public const string DeliveryStatesUnlock = "delivery:states:unlock";
    public const string DeliveryReleasesRead = "delivery:releases:read";
    public const string DeliveryReleasesWrite = "delivery:releases:write";
    public const string DeliveryReleasesPromote = "delivery:releases:promote";
    public const string DeliveryEnvironmentsRead = "delivery:environments:read";
    public const string DeliveryEnvironmentsWrite = "delivery:environments:write";
    public const string DeliveryEnvironmentsArchive = "delivery:environments:archive";
    public const string DeliveryPlacementRulesRead = "delivery:placement-rules:read";
    public const string DeliveryPlacementRulesWrite = "delivery:placement-rules:write";
    public const string DeliveryPlacementRulesArchive = "delivery:placement-rules:archive";
    public const string DeliveryEnvironmentInstancesRead = "delivery:environment-instances:read";
    public const string DeliveryEnvironmentInstancesWrite = "delivery:environment-instances:write";
    public const string DeliveryWorkloadInstancesRead = "delivery:workload-instances:read";
    public const string DeliveryWorkloadInstancesWrite = "delivery:workload-instances:write";
    // ── Automation ──
    public const string AutomationWorkflowsRead = "automation:workflows:read";
    public const string AutomationWorkflowsWrite = "automation:workflows:write";
    public const string AutomationWorkflowsCancel = "automation:workflows:cancel";
    public const string AutomationWorkflowsApprove = "automation:workflows:approve";
    // ── Infrastructure ──
    public const string InfrastructureBlueprintsRead = "infrastructure:blueprints:read";
    public const string InfrastructureBlueprintsWrite = "infrastructure:blueprints:write";
    public const string InfrastructureBlueprintsArchive = "infrastructure:blueprints:archive";
    public const string InfrastructureArtifactsRead = "infrastructure:artifacts:read";
    public const string InfrastructureArtifactsWrite = "infrastructure:artifacts:write";
    public const string InfrastructureArtifactsQuarantine = "infrastructure:artifacts:quarantine";
    public const string InfrastructureExecutionTargetsRead = "infrastructure:execution-targets:read";
    public const string InfrastructureExecutionTargetsWrite = "infrastructure:execution-targets:write";
    public const string InfrastructureExecutionTargetsArchive = "infrastructure:execution-targets:archive";
    public const string InfrastructureCredentialsRead = "infrastructure:credentials:read";
    public const string InfrastructureCredentialsWrite = "infrastructure:credentials:write";
    // ── Governance ──
    public const string GovernancePoliciesRead = "governance:policies:read";
    public const string GovernancePoliciesWrite = "governance:policies:write";
    public const string GovernancePoliciesArchive = "governance:policies:archive";
    public const string GovernanceAuditLogRead = "governance:audit-log:read";
    // ── Organization ──
    public const string OrganizationUsersRead = "organization:users:read";
    public const string OrganizationUsersInvite = "organization:users:invite";
    public const string OrganizationUsersManage = "organization:users:manage";
    public const string OrganizationGroupsRead = "organization:groups:read";
    public const string OrganizationGroupsWrite = "organization:groups:write";
    public const string OrganizationGroupsManage = "organization:groups:manage";
    public const string OrganizationRolesRead = "organization:roles:read";
    public const string OrganizationRolesManage = "organization:roles:manage";
    // Separate from users:read on purpose: which machines exist, what they reach and which of them may act
    // for a person is more sensitive than a staff list, and is the first thing worth enumerating during an
    // incident.
    public const string OrganizationServiceAccountsRead = "organization:service-accounts:read";
    public const string OrganizationServiceAccountsManage = "organization:service-accounts:manage";

    // One's own inbox: every role reads it, and what it holds is only ever the caller's own (ADR019). Delivering
    // into inboxes is the platform's, from the events it records; an Administrator may ask for an entry's delivery
    // again, which delivers nothing twice.
    public const string OrganizationNotificationsRead = "organization:notifications:read";
    public const string OrganizationNotificationsDeliver = "organization:notifications:deliver";
}
