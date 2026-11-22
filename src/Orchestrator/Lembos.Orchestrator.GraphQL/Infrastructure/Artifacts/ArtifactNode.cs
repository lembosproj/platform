using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.Components;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;

[ObjectType<ArtifactModel>]
public static partial class ArtifactNode
{
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<ComponentModel?> GetComponentAsync(
        [Parent] ArtifactModel artifact,
        IComponentByIdDataLoader componentById,
        CancellationToken cancellationToken) =>
        await componentById.LoadAsync(artifact.ComponentId, cancellationToken);

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] ArtifactModel artifact,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(artifact.OwnerId, cancellationToken);
}
