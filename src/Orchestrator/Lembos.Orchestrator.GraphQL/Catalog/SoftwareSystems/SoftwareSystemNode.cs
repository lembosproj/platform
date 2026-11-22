using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

[ObjectType<SoftwareSystemModel>]
public static partial class SoftwareSystemNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] SoftwareSystemModel system,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(system.OwnerId, cancellationToken);

    /// <summary>The business domain this system is filed under, if it has been placed in one.</summary>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<BusinessDomainModel?> GetBusinessDomainAsync(
        [Parent] SoftwareSystemModel system,
        IBusinessDomainByIdDataLoader businessDomainById,
        CancellationToken cancellationToken) =>
        system.BusinessDomainId is { } id
            ? await businessDomainById.LoadAsync(id, cancellationToken)
            : null;
}
