using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

[ObjectType<BusinessDomainModel>]
public static partial class BusinessDomainNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] BusinessDomainModel domain,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(domain.OwnerId, cancellationToken);

    /// <summary>
    /// The domain this one sits under, if any. A parent is always strictly broader than its child.
    /// </summary>
    /// <remarks>
    /// Self-referential, so a caller walks the hierarchy in one request. The batch makes each level of a tree cost
    /// one query, not one per node.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<BusinessDomainModel?> GetParentAsync(
        [Parent] BusinessDomainModel domain,
        IBusinessDomainByIdDataLoader businessDomainById,
        CancellationToken cancellationToken) =>
        domain.ParentBusinessDomainId is { } id
            ? await businessDomainById.LoadAsync(id, cancellationToken)
            : null;
}
