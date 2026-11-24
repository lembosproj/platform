using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.Components;

/// <summary>The fields a component has beyond its own row.</summary>
/// <remarks>
/// <c>dependencies</c> is not resolved here: it is a converted column that arrives with the row (see ADR009).
/// </remarks>
[ObjectType<ComponentModel>]
public static partial class ComponentNode
{
    /// <summary>What declares a dependency on this component. Its own row does not hold these edges.</summary>
    /// <remarks>
    /// Gated on reading components, because nearly every dependent is a component. A reader who holds this and not
    /// the resource permission sees a resource dependent's name here. They are already reading the component.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<IReadOnlyList<CatalogDependentDto>> GetDependentsAsync(
        [Parent] ComponentModel component,
        IDependentsByTargetIdDataLoader dependentsByTargetId,
        CancellationToken cancellationToken) =>
        await dependentsByTargetId.LoadAsync(component.Id, cancellationToken) ?? [];

    /// <summary>
    /// The dependencies this component's spec versions in service read outputs from, a row per version and entry. Removing
    /// one of these is refused until no version in service reads it.
    /// </summary>
    [Operation<ListComponentDependencyReadsQuery>]
    public static async Task<IReadOnlyList<DependencyReadDto>> GetDependencyReadsAsync(
        [Parent] ComponentModel component,
        IDependencyReadsByComponentIdDataLoader dependencyReads,
        CancellationToken cancellationToken) =>
        await dependencyReads.LoadAsync(component.Id, cancellationToken) ?? [];

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] ComponentModel component,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(component.OwnerId, cancellationToken);

    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<BlueprintModel?> GetBlueprintAsync(
        [Parent] ComponentModel component,
        IBlueprintByIdDataLoader blueprintById,
        CancellationToken cancellationToken) =>
        await blueprintById.LoadAsync(component.BlueprintId, cancellationToken);

    [FieldPermission(PermissionNames.CatalogSystemsRead)]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemAsync(
        [Parent] ComponentModel component,
        ISoftwareSystemByIdDataLoader softwareSystemById,
        CancellationToken cancellationToken) =>
        await softwareSystemById.LoadAsync(component.SoftwareSystemId, cancellationToken);

    /// <summary>The component this one is a part of, if it is nested inside another.</summary>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<ComponentModel?> GetParentAsync(
        [Parent] ComponentModel component,
        IComponentByIdDataLoader componentById,
        CancellationToken cancellationToken) =>
        component.ParentComponentId is { } id
            ? await componentById.LoadAsync(id, cancellationToken)
            : null;
}
