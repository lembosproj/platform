using DispatchR;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Overview;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.Overview;

[ObjectType<EntityOverviewModel>]
public static partial class EntityOverviewNode
{
    private const int RecentWork = 5;

    /// <summary>The group that owns it.</summary>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] EntityOverviewModel entity,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(entity.OwnerId, cancellationToken);

    /// <summary>Everywhere it is placed and not torn down, by environment and slot.</summary>
    [Operation<ListPlacementOverviewsQuery>]
    public static async Task<IReadOnlyList<PlacementOverviewModel>> GetPlacementsAsync(
        [Parent] EntityOverviewModel entity,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPlacementOverviewsQuery, IReadOnlyList<PlacementOverviewModel>>(
            new ListPlacementOverviewsQuery(entity.Id), cancellationToken);

    /// <summary>Its five newest pieces of work, newest first. <c>activity</c> lists the rest.</summary>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static async Task<IReadOnlyList<WorkflowSummaryDto>> GetRecentWorkAsync(
        [Parent] EntityOverviewModel entity,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        (await mediator.SendAsync<ListActivityQuery, Page<WorkflowSummaryDto>>(
            new ListActivityQuery(new ListActivityFilter(entity.Id), new PagingArguments(RecentWork)),
            cancellationToken)).Items;
}

[ObjectType<PlacementOverviewModel>]
public static partial class PlacementOverviewNode
{
    /// <summary>The environment it is placed in.</summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static async Task<EnvironmentModel?> GetEnvironmentAsync(
        [Parent] PlacementOverviewModel placement,
        IEnvironmentByIdDataLoader environmentById,
        CancellationToken cancellationToken) =>
        await environmentById.LoadAsync(placement.EnvironmentId, cancellationToken);

    /// <summary>The build that runs there; null for a resource, and where nothing stands.</summary>
    [FieldPermission(PermissionNames.InfrastructureArtifactsRead)]
    public static async Task<ArtifactModel?> GetArtifactAsync(
        [Parent] PlacementOverviewModel placement,
        IArtifactByIdDataLoader artifactById,
        CancellationToken cancellationToken) =>
        placement.ArtifactId is { } id ? await artifactById.LoadAsync(id, cancellationToken) : null;

    /// <summary>The tag of the spec version that runs there; null where nothing stands or the version is gone.</summary>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<string?> GetSpecVersionTagAsync(
        [Parent] PlacementOverviewModel placement,
        IInstanceSpecVersionByIdDataLoader specVersionById,
        CancellationToken cancellationToken) =>
        placement.SpecVersionId is { } id ? (await specVersionById.LoadAsync(id, cancellationToken))?.VersionTag : null;
}
