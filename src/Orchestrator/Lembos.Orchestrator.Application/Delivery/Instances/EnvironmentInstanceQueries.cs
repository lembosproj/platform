using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

// ── Read models ──

public sealed record EnvironmentDesiredStateDto(
    Guid EnvironmentVersionId,
    Guid? BlueprintVersionId,
    string? InputsJson);

public sealed record EnvironmentObservedStateDto(
    Guid? EnvironmentVersionId,
    Guid? BlueprintVersionId,
    string? InputsJson,
    HealthStatus Health,
    string? ReportedBy,
    bool IsAbsent);

/// <summary>A level of an environment's blueprint, built: its foundation, or one slot (ADR005).</summary>
/// <param name="IsLive">Whether the level stands. It says nothing about whether work may land here.</param>
public abstract record EnvironmentInstanceModel(
    Guid Id,
    InstanceType Type,
    Guid EnvironmentId,
    string EnvironmentName,
    InstanceLifecycle Lifecycle,
    EnvironmentDesiredStateDto Desired,
    EnvironmentObservedStateDto Observed,
    bool IsOutOfDate,
    bool IsLive,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments)
    : InstanceModel(
        Id, Type, EnvironmentId, Lifecycle, IsOutOfDate, DesiredSetAt, ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment,
        Deployments);

/// <summary>An environment's foundation: the landing zone every slot stands on, one per environment.</summary>
public sealed record FoundationInstanceModel(
    Guid Id,
    Guid EnvironmentId,
    string EnvironmentName,
    InstanceLifecycle Lifecycle,
    EnvironmentDesiredStateDto Desired,
    EnvironmentObservedStateDto Observed,
    bool IsOutOfDate,
    bool IsLive,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments)
    : EnvironmentInstanceModel(
        Id, InstanceType.Foundation, EnvironmentId, EnvironmentName, Lifecycle, Desired, Observed, IsOutOfDate, IsLive, DesiredSetAt,
        ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment, Deployments);

/// <summary>
/// One slot of one environment: what it should be, what it is, and where it is bound.
/// </summary>
/// <param name="RealizationOutputs">
/// What the substrate's provision produced — the <i>produced</i> half of <c>environment.outputs.*</c>. The
/// declared half is on the environment version.
/// </param>
/// <param name="IsOutOfDate">
/// Desired ≠ Observed. The slot is not built as its version asks, and a build would change it. This is never drift,
/// which is a change made outside Lembos to what stands. Health is left out. An environment that runs exactly the right
/// substrate but is unhealthy has an operational problem, not a convergence problem.
/// </param>
/// <param name="SlotStatus">
/// Whether work may land here — <c>Schedulable</c>, <c>Cordoned</c> or <c>Draining</c>. It is kept on the instance.
/// Null when the environment's version in force no longer declares the slot.
/// </param>
/// <param name="IsStanding">
/// Whether the slot stands: it is live, and its slot level was built at least once. This is what work lands on.
/// </param>
/// <param name="IsSchedulable">
/// Whether a new placement may land here: the slot is standing and schedulable. It checks both, because a reader who
/// checked only the realisation would place into a cordoned slot.
/// </param>
/// <param name="DrainingUntil">When a draining slot is meant to be empty, where its drain set a date.</param>
/// <param name="StateReason">Why the slot was cordoned or drained, where the person who did it gave a reason.</param>
/// <param name="StateChangedAt">
/// When the slot last changed state. Null for a slot that has always been schedulable.
/// </param>
public sealed record SlotInstanceModel(
    Guid Id,
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    InstanceLifecycle Lifecycle,
    EnvironmentDesiredStateDto Desired,
    EnvironmentObservedStateDto Observed,
    IReadOnlyList<EnvironmentTargetModel> Targets,
    DateTimeOffset? TargetBoundAt,
    IReadOnlyList<EnvironmentOutputDto> RealizationOutputs,
    bool IsOutOfDate,
    bool IsLive,
    bool IsStanding,
    SlotStatus? SlotStatus,
    bool IsSchedulable,
    DateTimeOffset? DesiredSetAt,
    DateTimeOffset? ObservedAt,
    DateTimeOffset? LastHealthyAt,
    Guid OwnerId,
    AuditDto Audit,
    DeploymentDto? Deployment,
    IReadOnlyList<DeploymentDto> Deployments,
    DateTimeOffset? DrainingUntil = null,
    string? StateReason = null,
    DateTimeOffset? StateChangedAt = null)
    : EnvironmentInstanceModel(
        Id, InstanceType.Slot, EnvironmentId, EnvironmentName, Lifecycle, Desired, Observed, IsOutOfDate, IsLive, DesiredSetAt,
        ObservedAt, LastHealthyAt, OwnerId, Audit, Deployment, Deployments);

/// <summary>Where an environment version stands built now: its foundation, and how many of its slots.</summary>
public sealed record EnvironmentVersionUseDto(bool Foundation, int Slots);

public interface IEnvironmentInstanceReadStore
{
    /// <summary>
    /// The levels that stand built from each of <paramref name="versionIds"/>. A version that no level is built from
    /// has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, EnvironmentVersionUseDto>> CountBuiltFromVersionsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default);

    Task<SlotInstanceModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The foundations of several environments at once, by environment. A missing entry means that the environment's
    /// foundation has never been realised.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, FoundationInstanceModel>> GetFoundationsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving one per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, SlotInstanceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The realisations of several environments at once, keyed by parent id. This is the batch behind that field on the
    /// schema, so a page never loads them one parent at a time.
    /// </summary>
    Task<ILookup<Guid, SlotInstanceModel>> GetForEnvironmentsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default);

    /// <summary>
    /// Realisations whose observed state differs from the desired state. This is the reconciler's queue, and the estate
    /// view of what is not what somebody asked for.
    /// </summary>
    /// <param name="ownerIds">Only what these groups own — the home page's "in yours". Null for everything.</param>
    Task<IReadOnlyList<EnvironmentInstanceModel>> ListOutOfDateAsync(IReadOnlyList<Guid>? ownerIds = null, CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
public sealed record GetEnvironmentInstanceByIdQuery(Guid Id)
    : IQuery<GetEnvironmentInstanceByIdQuery, SlotInstanceModel?>;

internal sealed class GetEnvironmentInstanceByIdQueryHandler(IEnvironmentInstanceReadStore store)
    : IRequestHandler<GetEnvironmentInstanceByIdQuery, ValueTask<SlotInstanceModel?>>
{
    public async ValueTask<SlotInstanceModel?> Handle(
        GetEnvironmentInstanceByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

/// <summary>
/// Realisations that are out of date: they are not built as their version asks. This is the estate's work queue on
/// the environment layer.
/// </summary>
/// <param name="OwnerIds">Only what these groups own. Null for everything.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
public sealed record ListOutOfDateEnvironmentInstancesQuery(IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListOutOfDateEnvironmentInstancesQuery, IReadOnlyList<EnvironmentInstanceModel>>;

internal sealed class ListOutOfDateEnvironmentInstancesQueryHandler(IEnvironmentInstanceReadStore store)
    : IRequestHandler<ListOutOfDateEnvironmentInstancesQuery, ValueTask<IReadOnlyList<EnvironmentInstanceModel>>>
{
    public async ValueTask<IReadOnlyList<EnvironmentInstanceModel>> Handle(
        ListOutOfDateEnvironmentInstancesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListOutOfDateAsync(request.OwnerIds, cancellationToken);
}
