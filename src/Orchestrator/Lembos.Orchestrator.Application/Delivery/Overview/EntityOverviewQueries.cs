using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;

namespace Lembos.Orchestrator.Application.Delivery.Overview;

// ── Read models ──

/// <summary>
/// A component or a resource in one answer: what it is, who owns it, where it runs, whether it is up to date there, and
/// its latest work.
/// </summary>
/// <param name="Type">What it is: <c>component</c> or <c>resource</c>.</param>
/// <param name="Name">Its qualified name.</param>
/// <param name="Status"><c>Active</c> or <c>Archived</c>.</param>
/// <param name="Lifecycle">A component's lifecycle stage; null for a resource, which has none.</param>
public sealed record EntityOverviewModel(
    string Type,
    Guid Id,
    string Name,
    string? Description,
    string? Lifecycle,
    [property: AcceptedValues(typeof(ComponentStatus))] string Status,
    Guid OwnerId);

/// <summary>What stands at one place an entity is placed: a slot of an environment.</summary>
/// <param name="InstanceId">The workload instance there, to read the rest of it by.</param>
/// <param name="Status">What stands there, or what is being done to it.</param>
/// <param name="IsOutOfDate">A deploy would change it: it does not run the versions it is asked to run.</param>
/// <param name="HasDrifted">A drift check found a change made outside Lembos.</param>
/// <param name="Health"><c>Healthy</c>, <c>Degraded</c>, <c>Unhealthy</c>, or <c>Unknown</c> where nothing has reported.</param>
/// <param name="ObservedAt">
/// When anything last reported on it, a health check or a drift check; null where nothing has reported yet.
/// </param>
/// <param name="LastHealthyAt">When it was last reported healthy; null where it never was.</param>
/// <param name="DeployedAt">When the deployment that stands was made; null where nothing stands.</param>
/// <param name="ArtifactId">The build that runs there; null for a resource, and where nothing stands.</param>
/// <param name="SpecVersionId">The spec version that runs there; null where nothing stands.</param>
/// <param name="Addresses">The web addresses it answers at.</param>
public sealed record PlacementOverviewModel(
    Guid InstanceId,
    Guid EnvironmentId,
    string SlotName,
    StandingStatus Status,
    bool IsOutOfDate,
    bool HasDrifted,
    [property: AcceptedValues(typeof(HealthStatus))] string Health,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    DateTimeOffset? DeployedAt,
    Guid? ArtifactId,
    Guid? SpecVersionId,
    IReadOnlyList<InstanceAddressDto> Addresses);

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetComponentOverviewQuery(Guid Id) : IQuery<GetComponentOverviewQuery, EntityOverviewModel?>;

internal sealed class GetComponentOverviewQueryHandler(IComponentReadStore components)
    : IRequestHandler<GetComponentOverviewQuery, ValueTask<EntityOverviewModel?>>
{
    public async ValueTask<EntityOverviewModel?> Handle(
        GetComponentOverviewQuery request,
        CancellationToken cancellationToken) =>
        await components.GetByIdAsync(request.Id, cancellationToken) is { } component
            ? new EntityOverviewModel(
                CatalogEntityTypes.Component, component.Id, component.QualifiedName, component.Metadata.Description,
                component.Lifecycle, component.Status.ToString(), component.OwnerId)
            : null;
}

[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record GetResourceOverviewQuery(Guid Id) : IQuery<GetResourceOverviewQuery, EntityOverviewModel?>;

internal sealed class GetResourceOverviewQueryHandler(IResourceReadStore resources)
    : IRequestHandler<GetResourceOverviewQuery, ValueTask<EntityOverviewModel?>>
{
    public async ValueTask<EntityOverviewModel?> Handle(
        GetResourceOverviewQuery request,
        CancellationToken cancellationToken) =>
        await resources.GetByIdAsync(request.Id, cancellationToken) is { } resource
            ? new EntityOverviewModel(
                CatalogEntityTypes.Resource, resource.Id, resource.QualifiedName, resource.Metadata.Description,
                Lifecycle: null, resource.Status.ToString(), resource.OwnerId)
            : null;
}

/// <summary>Everywhere an entity is placed and not torn down, with what stands there.</summary>
/// <remarks>
/// A query of its own rather than part of the entity's, because where something runs is read under another permission
/// than what it is (ADR006).
/// </remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListPlacementOverviewsQuery(Guid SubjectId)
    : IQuery<ListPlacementOverviewsQuery, IReadOnlyList<PlacementOverviewModel>>;

internal sealed class ListPlacementOverviewsQueryHandler(
    IWorkloadInstanceReadStore instances,
    IGroupExecutionReadStore executions)
    : IRequestHandler<ListPlacementOverviewsQuery, ValueTask<IReadOnlyList<PlacementOverviewModel>>>
{
    public async ValueTask<IReadOnlyList<PlacementOverviewModel>> Handle(
        ListPlacementOverviewsQuery request,
        CancellationToken cancellationToken)
    {
        var placed = await instances.ListPlacedAsync(request.SubjectId, cancellationToken);
        var latest = await executions.GetLatestAtAsync([.. placed.Select(instance => instance.Id)], cancellationToken);

        return
        [
            .. placed.Select(instance => new PlacementOverviewModel(
                instance.Id,
                instance.EnvironmentId,
                instance.SlotName,
                InstanceStandings.Of(instance, latest.GetValueOrDefault(instance.Id)).Status,
                instance.IsOutOfDate,
                instance.HasDrifted,
                instance.Observed.Health,
                instance.ObservedAt,
                instance.LastHealthyAt,
                instance.Deployment?.DeployedAt,
                instance.Deployment?.ArtifactId,
                instance.Deployment?.SpecVersionId,
                instance.Addresses))
        ];
    }
}
