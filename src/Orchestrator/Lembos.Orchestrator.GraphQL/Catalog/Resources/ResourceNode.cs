using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.Resources;

/// <summary>The fields a resource has beyond its own row.</summary>
/// <remarks>
/// <c>dependencies</c> is not resolved here: it is a converted column that arrives with the row (see ADR009).
/// </remarks>
[ObjectType<ResourceModel>]
public static partial class ResourceNode
{
    /// <summary>What declares a dependency on this resource. Its own row does not hold these edges.</summary>
    /// <remarks>
    /// Gated on reading components, because nearly every dependent is a component. The other dependents are resources.
    /// A reader who holds this and not the resource permission sees a resource dependent's name here. They are
    /// already reading the resource.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<IReadOnlyList<CatalogDependentDto>> GetDependentsAsync(
        [Parent] ResourceModel resource,
        IDependentsByTargetIdDataLoader dependentsByTargetId,
        CancellationToken cancellationToken) =>
        await dependentsByTargetId.LoadAsync(resource.Id, cancellationToken) ?? [];

    /// <summary>
    /// The dependencies this resource's spec versions in service read outputs from, a row per version and entry. Removing
    /// one of these is refused until no version in service reads it.
    /// </summary>
    [Operation<ListResourceDependencyReadsQuery>]
    public static async Task<IReadOnlyList<DependencyReadDto>> GetDependencyReadsAsync(
        [Parent] ResourceModel resource,
        IDependencyReadsByResourceIdDataLoader dependencyReads,
        CancellationToken cancellationToken) =>
        await dependencyReads.LoadAsync(resource.Id, cancellationToken) ?? [];

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] ResourceModel resource,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(resource.OwnerId, cancellationToken);

    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<BlueprintModel?> GetBlueprintAsync(
        [Parent] ResourceModel resource,
        IBlueprintByIdDataLoader blueprintById,
        CancellationToken cancellationToken) =>
        await blueprintById.LoadAsync(resource.BlueprintId, cancellationToken);

    [FieldPermission(PermissionNames.CatalogSystemsRead)]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemAsync(
        [Parent] ResourceModel resource,
        ISoftwareSystemByIdDataLoader softwareSystemById,
        CancellationToken cancellationToken) =>
        await softwareSystemById.LoadAsync(resource.SoftwareSystemId, cancellationToken);
}
