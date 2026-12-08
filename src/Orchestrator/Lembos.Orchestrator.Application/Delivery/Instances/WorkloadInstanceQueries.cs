using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

// ── Read models ──

/// <summary>
/// What <em>should</em> be running: the blueprint version that builds it, the artifact it runs, the values
/// they resolved to, and the intent the pins were derived from.
/// <para>
/// Everything is pinned to a version rather than tracking "latest", which is what makes a deployment
/// reproducible and lets staging sit a version ahead of production.
/// </para>
/// </summary>
public sealed record DesiredStateDto(
    Guid BlueprintVersionId,
    string? InputsJson = null,
    Guid? ArtifactId = null,
    Guid? InstanceSpecVersionId = null,
    Guid? EnvironmentVersionId = null);

/// <summary>
/// What <em>is</em> running, as last reported by whatever observes the runtime surface.
/// <para>
/// Health is carried but left out of drift. An instance that runs exactly what was asked for but is unhealthy has
/// not drifted. It has failed. Treating the two as one would make every incident look like a configuration problem.
/// </para>
/// </summary>
public sealed record ObservedStateDto(
    string Health,
    string? InputsJson = null,
    Guid? BlueprintVersionId = null,
    Guid? ArtifactId = null,
    string? ReportedBy = null);

/// <summary>
/// One place in an environment where something exists, with the fields that every type of instance has (ADR005).
/// </summary>
/// <param name="Deployment">The deployment here now, or null when there is none.</param>
/// <param name="Deployments">The deployments here, newest first: the last twenty, including the current one.</param>
public abstract record InstanceModel(
    Guid Id,
    InstanceType Type,
    Guid EnvironmentId,
    InstanceLifecycle Lifecycle,
    bool IsOutOfDate,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments);

/// <summary>
/// What one completed apply left deployed at an instance, and how that deployment ended. Its outputs are not read
/// here. What a level published is read where its names are, and a sensitive value never crosses this way.
/// </summary>
/// <param name="GroupExecutionId">The workflow's group execution that made it.</param>
/// <param name="ArtifactId">The build a component's deployment runs.</param>
/// <param name="EndedByGroupExecutionId">
/// The group execution whose finish ended it: the deployment after it, a rollback, or a teardown. Null when nothing
/// has ended it.
/// </param>
/// <param name="CanBeReturnedTo">
/// Whether a rollback may return to it. It must have run a build and been replaced, not rolled back, taken away or
/// still deployed. It must also have run a different build, spec version or blueprint version from the current
/// deployment. The server works this out, so a page offers "Roll back to this" only where the rollback would be
/// accepted.
/// </param>
public sealed record DeploymentDto(
    Guid? GroupExecutionId,
    DateTimeOffset DeployedAt,
    Guid BlueprintVersionId,
    BlueprintToolType ToolType,
    Guid? ExecutionTargetId,
    Guid? ArtifactId,
    Guid? SpecVersionId,
    Guid? EnvironmentVersionId,
    DeploymentEnding? Ending,
    DateTimeOffset? EndedAt,
    Guid? EndedByGroupExecutionId,
    bool CanBeReturnedTo = false);

/// <summary>One workload in one slot of one environment: what it should run, and what it runs.</summary>
/// <param name="SlotState">
/// The state of the slot it is placed in — schedulable, cordoned or draining. Null where the environment's version in
/// force no longer declares the slot.
/// </param>
/// <param name="SlotDrainingUntil">When a draining slot is meant to be empty, where its drain set a date.</param>
/// <param name="MustLeave">
/// The slot is draining and this placement is still in it. Its owner publishes a spec version that no longer names
/// the slot, and tears the placement down. Nothing new is released there in the meantime. Nothing is removed for the
/// owners, not even at the deadline.
/// </param>
/// <param name="IsOverdue">
/// It must leave, and the drain's deadline has passed. The server works this out, so a page shows the alert without
/// deciding.
/// </param>
/// <param name="IsOutOfDate">
/// What runs is not the versions it is asked to run — a release under way or one that did not finish — so a deploy
/// would change it (ADR005). This is not drift. <c>HasDrifted</c> says that a drift check found a change made outside
/// Lembos.
/// </param>
public abstract record WorkloadInstanceModel(
    Guid Id,
    InstanceType Type,
    string SubjectType,
    Guid SubjectId,
    Guid EnvironmentId,
    string SlotName,
    InstanceLifecycle Lifecycle,
    DesiredStateDto Desired,
    ObservedStateDto Observed,
    bool HasDrifted,
    bool AwaitingFirstObservation,
    bool IsHealthy,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments,
    string? SlotState = null,
    DateTimeOffset? SlotDrainingUntil = null,
    bool MustLeave = false,
    bool IsOverdue = false,
    bool IsOutOfDate = false)
    : InstanceModel(
        Id, Type, EnvironmentId, Lifecycle, IsOutOfDate, DesiredSetAt, ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment,
        Deployments)
{
    /// <summary>
    /// Where it answers: the outputs of the deployment that stands that are web addresses. Empty where nothing stands or
    /// none is. The server picks them, so a page draws links without reading outputs.
    /// </summary>
    public IReadOnlyList<InstanceAddressDto> Addresses { get; init; } = [];
}

/// <summary>An address a placement answers at, from an output of the deployment that stands.</summary>
/// <param name="Name">The output that published it, such as <c>url</c>.</param>
public sealed record InstanceAddressDto(string Name, string Url);

/// <summary>A component in one slot of one environment.</summary>
public sealed record ComponentInstanceModel(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    Guid EnvironmentId,
    string SlotName,
    InstanceLifecycle Lifecycle,
    DesiredStateDto Desired,
    ObservedStateDto Observed,
    bool HasDrifted,
    bool AwaitingFirstObservation,
    bool IsHealthy,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments,
    string? SlotState = null,
    DateTimeOffset? SlotDrainingUntil = null,
    bool MustLeave = false,
    bool IsOverdue = false,
    bool IsOutOfDate = false)
    : WorkloadInstanceModel(
        Id, InstanceType.Component, SubjectType, SubjectId, EnvironmentId, SlotName, Lifecycle, Desired, Observed, HasDrifted,
        AwaitingFirstObservation, IsHealthy, DesiredSetAt, ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment,
        Deployments, SlotState, SlotDrainingUntil, MustLeave, IsOverdue, IsOutOfDate);

/// <summary>A resource in one slot of one environment.</summary>
public sealed record ResourceInstanceModel(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    Guid EnvironmentId,
    string SlotName,
    InstanceLifecycle Lifecycle,
    DesiredStateDto Desired,
    ObservedStateDto Observed,
    bool HasDrifted,
    bool AwaitingFirstObservation,
    bool IsHealthy,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments,
    string? SlotState = null,
    DateTimeOffset? SlotDrainingUntil = null,
    bool MustLeave = false,
    bool IsOverdue = false,
    bool IsOutOfDate = false)
    : WorkloadInstanceModel(
        Id, InstanceType.Resource, SubjectType, SubjectId, EnvironmentId, SlotName, Lifecycle, Desired, Observed, HasDrifted,
        AwaitingFirstObservation, IsHealthy, DesiredSetAt, ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment,
        Deployments, SlotState, SlotDrainingUntil, MustLeave, IsOverdue, IsOutOfDate);

/// <summary>
/// The values <see cref="WorkloadInstanceModel.SubjectType"/> takes, for a caller of this layer that must not
/// name the domain's catalog vocabulary to compare against one.
/// </summary>
public static class WorkloadInstanceSubjectTypes
{
    public const string Component = Domain.Aggregates.Catalog.CatalogEntityTypes.Component;
    public const string Resource = Domain.Aggregates.Catalog.CatalogEntityTypes.Resource;
}

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IWorkloadInstanceReadStore
{
    /// <summary>
    /// How many placements run each of <paramref name="versionIds"/> now. A version no placement runs has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountRunningSpecVersionsAsync(IReadOnlyList<Guid> versionIds, CancellationToken ct = default);

    Task<WorkloadInstanceModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<WorkloadInstanceModel>> ListAsync(
        ListWorkloadInstancesQuery query,
        CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<WorkloadInstanceModel>> ListPageAsync(
        ListWorkloadInstancesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>The reconciliation work list: observed does not match desired.</summary>
    /// <param name="ownerIds">Only what these groups own — the home page's "in yours". Null for everything.</param>
    Task<IReadOnlyList<WorkloadInstanceModel>> ListDriftedAsync(IReadOnlyList<Guid>? ownerIds = null, CancellationToken ct = default);

    /// <summary>
    /// Placements that are still in a slot their environment is draining. Each one is its owner's to move.
    /// </summary>
    /// <param name="ownerIds">Only what these groups own — the home page's "in yours". Null for everything.</param>
    Task<IReadOnlyList<WorkloadInstanceModel>> ListInDrainingSlotsAsync(
        IReadOnlyList<Guid>? ownerIds = null,
        CancellationToken ct = default);

    /// <summary>The placements whose current deployment runs the build <paramref name="artifactId"/>.</summary>
    Task<IReadOnlyList<WorkloadInstanceModel>> ListRunningAsync(Guid artifactId, CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves a workload instance per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, WorkloadInstanceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetWorkloadInstanceByIdQuery(Guid Id)
    : IQuery<GetWorkloadInstanceByIdQuery, WorkloadInstanceModel?>;

internal sealed class GetWorkloadInstanceByIdQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<GetWorkloadInstanceByIdQuery, ValueTask<WorkloadInstanceModel?>>
{
    public async ValueTask<WorkloadInstanceModel?> Handle(
        GetWorkloadInstanceByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

/// <summary>
/// The placements whose current deployment runs a build now, so a quarantine can say which slots still run what it
/// stops.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListPlacementsRunningArtifactQuery(Guid ArtifactId)
    : IQuery<ListPlacementsRunningArtifactQuery, IReadOnlyList<WorkloadInstanceModel>>;

internal sealed class ListPlacementsRunningArtifactQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<ListPlacementsRunningArtifactQuery, ValueTask<IReadOnlyList<WorkloadInstanceModel>>>
{
    public async ValueTask<IReadOnlyList<WorkloadInstanceModel>> Handle(
        ListPlacementsRunningArtifactQuery request,
        CancellationToken cancellationToken) =>
        await store.ListRunningAsync(request.ArtifactId, cancellationToken);
}

[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListWorkloadInstancesQuery(
    string? Type = null,
    Guid? SubjectId = null,
    Guid? EnvironmentId = null,
    string? Lifecycle = null,
    string? Health = null,
    bool? DriftedOnly = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    string? SlotName = null,
    IReadOnlyList<Guid>? OwnerIds = null,
    string? Search = null)
    : IQuery<ListWorkloadInstancesQuery, PagedResult<WorkloadInstanceModel>>;

internal sealed class ListWorkloadInstancesQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<ListWorkloadInstancesQuery, ValueTask<PagedResult<WorkloadInstanceModel>>>
{
    public async ValueTask<PagedResult<WorkloadInstanceModel>> Handle(
        ListWorkloadInstancesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListWorkloadInstancesQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListWorkloadInstancesPageQuery(ListWorkloadInstancesQuery Filter, PagingArguments Paging)
    : IQuery<ListWorkloadInstancesPageQuery, Page<WorkloadInstanceModel>>;

internal sealed class ListWorkloadInstancesPageQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<ListWorkloadInstancesPageQuery, ValueTask<Page<WorkloadInstanceModel>>>
{
    public async ValueTask<Page<WorkloadInstanceModel>> Handle(
        ListWorkloadInstancesPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// WorkloadInstances whose observed state does not match their desired state — the reconciliation work list, and
/// the platform's actual workload.
/// </summary>
/// <param name="OwnerIds">Only what these groups own. Null for everything.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListDriftedWorkloadInstancesQuery(IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListDriftedWorkloadInstancesQuery, IReadOnlyList<WorkloadInstanceModel>>;

internal sealed class ListDriftedWorkloadInstancesQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<ListDriftedWorkloadInstancesQuery, ValueTask<IReadOnlyList<WorkloadInstanceModel>>>
{
    public async ValueTask<IReadOnlyList<WorkloadInstanceModel>> Handle(
        ListDriftedWorkloadInstancesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListDriftedAsync(request.OwnerIds, cancellationToken);
}

/// <summary>
/// Placements in slots that their environment is draining, soonest deadline first. This is the home page's "action
/// needed" list. Each placement is its owner's to move off the slot, and the environment's owner has said so.
/// </summary>
/// <param name="OwnerIds">Only what these groups own. Null for everything.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListPlacementsInDrainingSlotsQuery(IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListPlacementsInDrainingSlotsQuery, IReadOnlyList<WorkloadInstanceModel>>;

internal sealed class ListPlacementsInDrainingSlotsQueryHandler(IWorkloadInstanceReadStore store)
    : IRequestHandler<ListPlacementsInDrainingSlotsQuery, ValueTask<IReadOnlyList<WorkloadInstanceModel>>>
{
    public async ValueTask<IReadOnlyList<WorkloadInstanceModel>> Handle(
        ListPlacementsInDrainingSlotsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListInDrainingSlotsAsync(request.OwnerIds, cancellationToken);
}
