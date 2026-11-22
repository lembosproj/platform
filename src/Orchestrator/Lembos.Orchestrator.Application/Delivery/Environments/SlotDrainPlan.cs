using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>What moving one occupant off a draining slot needs.</summary>
public enum SlotOccupantAction
{
    /// <summary>
    /// Nothing is needed from its owner. The spec also names another slot of this environment, so the workload keeps
    /// running there and this instance is terminated.
    /// </summary>
    Terminate = 1,

    /// <summary>
    /// A new spec version that picks another slot. The platform does not move it automatically, because a single slot
    /// may be a residency choice, and that choice belongs to the spec's owner.
    /// </summary>
    NewSpecVersion = 2,

    /// <summary>Placed by hand, with no intent to read. Somebody places it elsewhere and ends this one.</summary>
    PlaceElsewhere = 3,

    /// <summary>A resource whose retention permits decommissioning it. Somebody still has to decide to do it.</summary>
    Decommission = 4,

    /// <summary>A resource whose retention forbids deleting it. The drain cannot finish while it exists.</summary>
    DeletionProtected = 5,

    /// <summary>Already being terminated. There is nothing to decide. The drain waits for it to finish.</summary>
    Leaving = 6
}

/// <param name="Blocked">
/// Whether the drain waits on somebody else's decision and not on work the platform can carry out. The decision is a
/// spec owner's publish, or a retention policy that forbids deletion.
/// </param>
/// <param name="SpecOwnerId">The group that has to act, when the action is a new spec version.</param>
/// <param name="OwnerId">The group that owns the placement. Tearing it down is this group's decision.</param>
/// <param name="CanTearDown">
/// Whether the reader may tear this placement down from here. It is true when the placement is not already leaving and
/// the reader reaches its owner. It matches what the command would accept, so the page offers only that (ADR006).
/// </param>
/// <param name="LeavingWorkflowId">The teardown workflow that removes it, when one is running.</param>
public sealed record SlotOccupantModel(
    Guid WorkloadInstanceId,
    string SubjectType,
    Guid SubjectId,
    string SubjectName,
    InstanceLifecycle Lifecycle,
    SlotOccupantAction Action,
    bool Blocked,
    string Detail,
    Guid? InstanceSpecId,
    Guid? SpecOwnerId,
    Guid OwnerId,
    bool CanTearDown,
    Guid? LeavingWorkflowId);

/// <summary>A release graph node of an in-service spec version that reaches into the slot.</summary>
/// <param name="BecomesUnreachable">
/// Whether draining this slot leaves the node nowhere to promote to. False when the node also covers another slot that
/// is not draining. In that case the node only narrows.
/// </param>
public sealed record SlotReleaseNodeModel(
    Guid InstanceSpecId,
    Guid SubjectId,
    Guid VersionId,
    string VersionTag,
    string NodeKey,
    bool BecomesUnreachable);

/// <summary>
/// Every occupant of one slot, and what moving each one off needs.
/// </summary>
/// <param name="SlotState">
/// The slot's state, from its instance. Null when the version in force declares no such slot, or when the slot was
/// never realised.
/// </param>
/// <param name="Deadline">The time by which the drain should empty the slot, if one was given.</param>
/// <param name="IsOverdue">
/// The deadline has passed and an occupant is still in the slot. This only reports a fact and causes nothing. The
/// platform removes nothing on its own, and the owners still decide whether to move or tear down their occupants.
/// </param>
/// <param name="IsEmpty">
/// No occupant is left in the slot. An environment version needs this before it may stop declaring the slot.
/// </param>
/// <param name="IsBlocked">Some occupant waits on a decision the platform cannot take.</param>
/// <param name="EnvironmentInstanceId">
/// The slot's realisation, which a teardown works on. Null when it was never built.
/// </param>
/// <param name="DrainWorkflowId">
/// The workflow that drains the slot, both while it waits for the slot to empty and while it tears the slot down. Null
/// when no workflow drains it.
/// </param>
public sealed record SlotDrainPlanModel(
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    SlotState? SlotState,
    DateTimeOffset? Deadline,
    bool IsOverdue,
    bool IsEmpty,
    bool IsBlocked,
    IReadOnlyList<SlotOccupantModel> Occupants,
    IReadOnlyList<SlotReleaseNodeModel> ReleaseNodes,
    Guid? EnvironmentInstanceId,
    Guid? DrainWorkflowId);

/// <summary>
/// Works out what a slot's drain needs. The query that shows it and the publish that refuses to drop a slot that still
/// has occupants both use it, so the two cannot disagree about "empty".
/// </summary>
internal static class SlotDrainPlanning
{
    /// <summary>
    /// The instances in a slot that are not yet terminated. An instance that is terminating counts. It still holds
    /// whatever it was built with until the work that removes it finishes.
    /// </summary>
    internal static async ValueTask<IReadOnlyList<WorkloadInstance>> OccupantsAsync(
        IWorkloadInstanceReader workloadInstances,
        Guid environmentId,
        string slotName,
        CancellationToken ct) =>
        [
            .. (await workloadInstances.GetByEnvironmentAsync(environmentId, ct))
                .Where(instance => string.Equals(instance.SlotName, slotName, StringComparison.Ordinal)
                    && instance.Lifecycle != InstanceLifecycle.Terminated)
                .OrderBy(instance => instance.SubjectRef.Type, StringComparer.Ordinal)
                .ThenBy(instance => instance.SubjectRef.Id)
        ];

    internal static async ValueTask<SlotDrainPlanModel> BuildAsync(
        Environment environment,
        string slotName,
        IWorkloadInstanceReader workloadInstances,
        IInstanceSpecReader specs,
        IComponentReader components,
        IResourceReader resources,
        IEnvironmentInstanceReader instances,
        IGroupExecutionReader executions,
        IOwnershipGuard ownership,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var name = SlotDefinition.NormaliseName(slotName);
        var version = environment.EffectiveVersion;
        var slot = version?.FindSlot(name);
        var draining = DrainingSlots.Of(await instances.GetForEnvironmentAsync(environment.Id, ct));

        // Slots of this environment a workload could keep running in once this one is emptied.
        var otherSlots = version?.Slots
            .Where(candidate => candidate.Name != name && !draining.Contains(environment.Id, candidate.Name))
            .Select(candidate => candidate.Name)
            .ToHashSet(StringComparer.Ordinal)
            ?? [];

        var environmentRef = environment.ToRef();
        var occupants = new List<SlotOccupantModel>();

        foreach (var instance in await OccupantsAsync(workloadInstances, environment.Id, name, ct))
        {
            var spec = await specs.GetBySubjectIdAsync(instance.SubjectRef.Id, ct);
            var subjectName = await SubjectNameAsync(instance.SubjectRef, components, resources, ct);

            // Leaving already has nothing left to ask for; otherwise the act is its owner's, and offered to them.
            var leaving = instance.Lifecycle == InstanceLifecycle.Terminating;
            var leavingWorkflowId = leaving ? (await executions.FindHolderAsync(instance.Id, ct))?.WorkflowId : null;
            var canTearDown = !leaving && await ownership.ReachesAsync(instance.OwnerId, ct);

            occupants.Add(Classify(instance, spec, subjectName, environmentRef, otherSlots, canTearDown, leavingWorkflowId));
        }

        var realisation = await instances.GetForSlotAsync(environment.Id, name, ct);

        var nodes = new List<SlotReleaseNodeModel>();

        foreach (var spec in await specs.ListWithReleaseGraphsAsync(ct))
        {
            foreach (var specVersion in spec.Versions.Where(candidate => candidate.IsResolvable))
            {
                foreach (var node in specVersion.ReleaseGraph?.Nodes ?? [])
                {
                    if (node.EnvironmentRef != environmentRef)
                        continue;

                    // A node covers every slot the version's intent names in its environment.
                    var covered = specVersion.Intent?.EntryFor(environmentRef)?.SlotNames
                        .Select(SlotDefinition.NormaliseName).ToList() ?? [];

                    if (!covered.Contains(name, StringComparer.Ordinal))
                        continue;

                    nodes.Add(new SlotReleaseNodeModel(
                        spec.Id,
                        spec.SubjectRef.Id,
                        specVersion.Id,
                        specVersion.VersionTag,
                        node.Key,
                        BecomesUnreachable: !covered.Any(otherSlots.Contains)));
                }
            }
        }

        return new SlotDrainPlanModel(
            environment.Id,
            environment.Name.ToString(),
            name,
            slot is null ? null : realisation?.State,
            slot is null ? null : realisation?.DrainingUntil,
            IsOverdue: slot is not null
                       && realisation is { State: SlotState.Draining, DrainingUntil: { } until }
                       && until <= now
                       && occupants.Count > 0,
            IsEmpty: occupants.Count == 0,
            IsBlocked: occupants.Any(occupant => occupant.Blocked),
            occupants,
            nodes,
            realisation?.Id,
            realisation is null ? null : (await SlotTeardown.FindDrainAsync(executions, realisation.Id, ct))?.WorkflowId);
    }

    private static SlotOccupantModel Classify(
        WorkloadInstance instance,
        InstanceSpec? spec,
        string subjectName,
        EntityRef environmentRef,
        IReadOnlySet<string> otherSlots,
        bool canTearDown,
        Guid? leavingWorkflowId)
    {
        SlotOccupantModel Occupant(SlotOccupantAction action, bool blocked, string detail) => new(
            instance.Id,
            instance.SubjectRef.Type,
            instance.SubjectRef.Id,
            subjectName,
            instance.Lifecycle,
            action,
            blocked,
            detail,
            spec?.Id,
            spec?.OwnerId,
            instance.OwnerId,
            canTearDown,
            leavingWorkflowId);

        if (instance.Lifecycle == InstanceLifecycle.Terminating)
            return Occupant(SlotOccupantAction.Leaving, false, "Already being terminated.");

        var version = spec?.EffectiveVersion;

        if (instance.SubjectRef.Type == CatalogEntityTypes.Resource)
        {
            // The retention of the spec version that placed it, which a teardown is held to; one nothing placed, or a
            // spec that never considered deletion, does not authorise one.
            var placedBy = instance.Desired.InstanceSpecVersionRef is { } placed ? spec?.FindVersion(placed.Id) : null;
            var retention = placedBy?.Retention ?? RetentionPolicy.Protected;

            return retention.PermitsDecommission
                ? Occupant(SlotOccupantAction.Decommission, false,
                    $"Retention permits decommissioning it ({retention}). Somebody still decides to.")
                : Occupant(SlotOccupantAction.DeletionProtected, true,
                    "Its retention forbids deleting it. The drain cannot finish while it stands; its owner "
                    + "moves the data or changes the retention first.");
        }

        if (version?.Intent is not { } intent)
        {
            return Occupant(SlotOccupantAction.PlaceElsewhere, true,
                "Placed by hand, with no intent saying where else it should run. Place it in another slot, "
                + "then terminate this one.");
        }

        var elsewhere = (intent.EntryFor(environmentRef)?.SlotNames ?? [])
            .Select(SlotDefinition.NormaliseName)
            .Where(otherSlots.Contains)
            .ToList();

        return elsewhere.Count > 0
            ? Occupant(SlotOccupantAction.Terminate, false,
                $"Also runs in {string.Join(", ", elsewhere.Select(slot => $"'{slot}'"))}, so this instance "
                + "is terminated and nothing else changes.")
            : Occupant(SlotOccupantAction.NewSpecVersion, true,
                $"Version '{version.VersionTag}' of its spec names no other slot here. Its owner publishes a "
                + "version that picks another — the platform does not, because one slot may be a residency "
                + "choice.");
    }

    private static async ValueTask<string> SubjectNameAsync(
        EntityRef subjectRef,
        IComponentReader components,
        IResourceReader resources,
        CancellationToken ct) =>
        subjectRef.Type switch
        {
            CatalogEntityTypes.Component =>
                (await components.GetAsync(subjectRef.Id, ct))?.Name.ToString() ?? subjectRef.Id.ToString(),
            CatalogEntityTypes.Resource =>
                (await resources.GetAsync(subjectRef.Id, ct))?.Name.ToString() ?? subjectRef.Id.ToString(),
            _ => subjectRef.Id.ToString()
        };
}

/// <summary>
/// What emptying one slot involves: each occupant and what moving it off needs, and the release graph nodes that stop
/// being reachable.
/// </summary>
/// <remarks>
/// Any slot can be asked about, draining or not, so an operator can read the cost before deciding to drain. A drain
/// blocked on a developer's publish stays blocked. This query reports it, and nothing here overrides it.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetSlotDrainPlanQuery(Guid EnvironmentId, string SlotName)
    : IQuery<GetSlotDrainPlanQuery, SlotDrainPlanModel>;

internal sealed class GetSlotDrainPlanQueryHandler(
    IEnvironmentReader environments,
    IWorkloadInstanceReader workloadInstances,
    IInstanceSpecReader specs,
    IComponentReader components,
    IResourceReader resources,
    IEnvironmentInstanceReader instances,
    IGroupExecutionReader executions,
    IOwnershipGuard ownership,
    TimeProvider clock)
    : IRequestHandler<GetSlotDrainPlanQuery, ValueTask<SlotDrainPlanModel>>
{
    public async ValueTask<SlotDrainPlanModel> Handle(
        GetSlotDrainPlanQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.EnvironmentId, cancellationToken)
            ?? throw new NotFoundException(EnvironmentHandlers.EntityType, request.EnvironmentId);

        return await SlotDrainPlanning.BuildAsync(
            environment, request.SlotName, workloadInstances, specs, components, resources, instances, executions,
            ownership, clock.GetUtcNow(), cancellationToken);
    }
}
