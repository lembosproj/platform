using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── Making it ──

/// <summary>
/// Makes the provision that builds a published environment version (ADR012). It has the foundation's group, then each
/// slot's group, behind a gate. The gate waits for the provision's turn and then asks before-deploy policy.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sent by publishing, never by a person.</b> An environment's version goes only into its own environment, so it is
/// built there rather than released. The provision is made as the person who published, so that person may never
/// approve the plans it asks approval for. Idempotent: for a version that already has a provision, the command returns
/// that provision.
/// </para>
/// <para>
/// <b>Laid out from the slots as they are when it is made.</b> A slot being emptied or torn down is left out. A slot
/// declared later is built by the next version's provision. Whether a level already stands as asked is decided when the
/// provision's turn comes, not here, because the work ahead of it may change what stands.
/// </para>
/// </remarks>
/// <returns>The provision's id, or <see cref="Guid.Empty"/> where there is nothing to build.</returns>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record ProvisionEnvironmentVersionCommand(Guid EnvironmentId, Guid VersionId)
    : ICommand<ProvisionEnvironmentVersionCommand>;

internal sealed class ProvisionEnvironmentVersionCommandHandler(
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    IBlueprintReader blueprints,
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    ICurrentPrincipal principal) : IRequestHandler<ProvisionEnvironmentVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ProvisionEnvironmentVersionCommand request, CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.EnvironmentId, cancellationToken)
            ?? throw new NotFoundException("Environment", request.EnvironmentId);

        var version = environment.FindVersion(request.VersionId)
            ?? throw new NotFoundException("EnvironmentVersion", request.VersionId);

        var versionRef = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id);

        // Asked again, as a trigger delivered twice asks: the version already has its provision.
        var made = await workflows.ListLatestAsync(WorkflowType.Provision, [environment.ToRef()], take: 50, cancellationToken);

        if (made.OfType<ProvisionWorkflow>().FirstOrDefault(workflow => workflow.BuildsVersion == versionRef) is { } provisioned)
            return provisioned.Id;

        var slots = (await instances.GetForEnvironmentAsync(environment.Id, cancellationToken))
            .Where(slot => !EnvironmentProvision.IsLeftOut(slot) && version.FindSlot(slot.SlotName) is not null)
            .ToList();

        var blueprintVersionRef = version.BlueprintVersionRef;

        if (slots.Count == 0)
            return Guid.Empty;

        var blueprint = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(blueprintVersionRef.Id, cancellationToken)
            ?? throw new NotFoundException("BlueprintVersion", blueprintVersionRef.Id);

        var foundation = await FoundationInstanceResolver.GetOrAddAsync(
            environment, version, instances, principal.PrincipalId, cancellationToken);

        var workflow = ProvisionWorkflow.ForVersion(
            environment.ToRef(), GroupsFor(environment, version, versionRef, blueprint, foundation, slots), version.PublishedById);

        workflows.Add(workflow);

        // The gate is reached as it is made, and that asks for the queue to be looked at (ADR012).
        foreach (var group in workflow.Groups)
            executions.Add(new GroupExecution(workflow, workflow.LatestAttempt!, group, version.PublishedById));

        return workflow.Id;
    }

    /// <summary>
    /// The foundation's group, then a group per slot where the blueprint has a slot level. Each slot's group comes
    /// after the foundation it stands on and after the slots it depends on.
    /// </summary>
    private static IReadOnlyList<ProvisionStepGroup> GroupsFor(
        Environment environment,
        EnvironmentVersion version,
        EntityRef versionRef,
        EnvironmentBlueprintVersion blueprint,
        FoundationInstance foundation,
        IReadOnlyList<SlotInstance> slots)
    {
        var environmentRef = environment.ToRef();
        var blueprintRef = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprint.Id);
        var bySlot = slots.ToDictionary(slot => slot.SlotName, StringComparer.Ordinal);

        // In the order the slots depend on one another, so each slot's group is laid out after the groups it follows.
        var ordered = SlotOrder.Rounds(version.Slots
                .Where(slot => bySlot.ContainsKey(slot.Name))
                .Select(slot => new OrderedSlot(slot.Name, slot.DependsOn)))
            .SelectMany(round => round)
            .ToList();

        // A foundation is under every slot, and every slot gives it the same targets and values (ADR011): the first will do.
        var foundationGroup = new ProvisionStepGroup(
            InstanceType.Foundation, foundation.ToRef(), environmentRef, ordered[0], BlueprintToolResolver.TypeOf(blueprint),
            blueprintRef, versionRef, specVersionRef: null);

        List<ProvisionStepGroup> groups = [foundationGroup];

        if (!blueprint.HasSlotLevel)
            return groups;

        var keys = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in ordered)
        {
            var after = version.FindSlot(name)!.DependsOn
                .Where(keys.ContainsKey)
                .Select(before => keys[before]);

            var group = new ProvisionStepGroup(
                InstanceType.Slot, bySlot[name].ToRef(), environmentRef, name,
                BlueprintToolResolver.TypeOf(blueprint, slotLevel: true), blueprintRef, versionRef, specVersionRef: null,
                after: [foundationGroup.Key, .. after]);

            keys[name] = group.Key;
            groups.Add(group);
        }

        return groups;
    }
}

/// <summary>The rules for laying out a version's provision and for giving it its turn.</summary>
internal static class EnvironmentProvision
{
    /// <summary>
    /// Whether a slot is left out of a version's provision. Nothing is built in a slot that is being emptied or torn
    /// down.
    /// </summary>
    internal static bool IsLeftOut(SlotInstance slot) =>
        slot.State == SlotStatus.Draining
        || slot.Lifecycle is InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown;

    /// <summary>
    /// Whether a slot is declared and waits for a provision to build it, so that a release cannot deploy there yet. A
    /// release refuses its stage for it, and a spec version's readiness says so before it is published.
    /// </summary>
    internal static bool AwaitsItsBuild(SlotInstance slot) => !slot.IsStanding && !IsLeftOut(slot);

    /// <summary>
    /// Asks <paramref name="slot"/> to be what <paramref name="version"/> declares for it, and keeps the values it was
    /// given. Those values are resolved elsewhere, and a publish is not a reason to drop them.
    /// </summary>
    internal static void AskFor(
        EnvironmentVersion version,
        SlotDefinition declared,
        SlotInstance slot,
        IEnvironmentInstanceRepository instances,
        Guid? byId)
    {
        var desired = EnvironmentDesiredState.For(version, declared, slot.Desired.InputsJson);

        if (desired == slot.Desired)
            return;

        slot.SetDesiredState(desired, byId);
        instances.Update(slot);
    }
}

// ── Its turn ──

/// <summary>
/// Gives the first of an environment's waiting provisions its turn, once the work made before it has finished and
/// nothing holds a level it builds. The other provisions say what they wait for (ADR012).
/// </summary>
/// <remarks>
/// <para>
/// <b>In the order they were made</b>, which is the order the versions were published. A provision waits while one made
/// before it is still waiting or running. So the versions are built one after the other, and the last one published is
/// what stands.
/// </para>
/// <para>
/// <b>When its turn comes</b>, one save does all of this. What it builds is asked to be what its version says. A slot
/// emptied or torn down since the provision was made is passed over. So is the foundation, where it already stands as
/// asked and slots stand on it. Before-deploy policy is asked about what is left. The first levels are reached, and that
/// holds them for this provision. A verdict that blocks fails the gate, and nothing is built. Retry asks again.
/// </para>
/// <para>
/// <b>Not held by a freeze.</b> A freeze holds releases into the environment, and the environment's own build is not a
/// release. It is sent when a provision's gate is reached and whenever work on the environment ends. When nothing has
/// changed, it changes nothing.
/// </para>
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record PassProvisionQueueCommand(Guid EnvironmentId) : ICommand<PassProvisionQueueCommand>;

internal sealed class PassProvisionQueueCommandHandler(
    IWorkflowReader workflows,
    IGroupExecutionRepository executions,
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    ICurrentPrincipal principal) : IRequestHandler<PassProvisionQueueCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PassProvisionQueueCommand request, CancellationToken cancellationToken)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, request.EnvironmentId);

        var queued = (await workflows.ListRunningAsync(WorkflowType.Provision, environmentRef, cancellationToken))
            .OfType<ProvisionWorkflow>()
            .Where(workflow => workflow.IsQueued)
            .OrderBy(workflow => workflow.CreatedAt)
            .ThenBy(workflow => workflow.Id)
            .ToList();

        for (var ahead = 0; ahead < queued.Count; ahead++)
        {
            var workflow = queued[ahead];
            var ran = await executions.ListForAttemptAsync(workflow.Id, workflow.LatestAttempt!.Sequence, cancellationToken);

            // Its turn came already: it is running, and the ones after it wait for it.
            if (ran.FirstOrDefault(execution => execution.GroupKey == Keys.Gate) is not { IsReached: true } gate
                || gate.FindStep(Keys.Queue) is not { IsEnded: false })
            {
                continue;
            }

            if (ahead > 0)
            {
                gate.WaitStep(
                    Keys.Queue,
                    ahead == 1
                        ? "Waits for the provision of this environment made before it."
                        : $"Waits for the {ahead} provisions of this environment made before it.",
                    principal.PrincipalId,
                    new AwaitQueueReport(ahead, 0));

                continue;
            }

            await TakeTurnAsync(workflow, gate, ran, queued.Select(other => other.Id).ToHashSet(), cancellationToken);
        }

        return request.EnvironmentId;
    }

    /// <param name="queued">
    /// The provisions of the environment waiting for their turn or running, this one among them.
    /// </param>
    private async ValueTask TakeTurnAsync(
        ProvisionWorkflow workflow,
        GroupExecution gate,
        IReadOnlyList<GroupExecution> ran,
        IReadOnlySet<Guid> queued,
        CancellationToken ct)
    {
        var by = principal.PrincipalId;
        var byKey = ran.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);

        // What this attempt still has to do: a group carried over from an attempt it passed in has ended.
        var levels = workflow.InstanceStepGroups
            .Where(group => byKey.GetValueOrDefault(group.Key) is { IsEnded: false })
            .ToList();

        var environment = await environments.GetAsync(workflow.Subject.Id, ct)
            ?? throw new NotFoundException("Environment", workflow.Subject.Id);

        var version = environment.FindVersion(workflow.BuildsVersion!.Id)
            ?? throw new NotFoundException("EnvironmentVersion", workflow.BuildsVersion.Id);

        // The slots it builds, or with no slot level the slots its foundation serves: those still standing that the
        // version declares.
        var slots = (await instances.GetForEnvironmentAsync(environment.Id, ct))
            .Where(slot => !EnvironmentProvision.IsLeftOut(slot) && version.FindSlot(slot.SlotName) is not null)
            .ToList();

        foreach (var group in levels.Where(group => group.Level == InstanceType.Slot))
        {
            if (slots.All(slot => slot.Id != group.RequireInstance().Id))
            {
                byKey[group.Key].MarkInactive(
                    $"Slot '{group.SlotName}' is being emptied or was torn down since this provision was made, so it is "
                    + "not built.",
                    by);
            }
        }

        // A foundation no slot stands on is not built, nor brought back where the environment was torn down meanwhile.
        if (slots.Count == 0 && levels.FirstOrDefault(group => group.Level == InstanceType.Foundation) is { } unneeded
            && !byKey[unneeded.Key].IsEnded)
        {
            byKey[unneeded.Key].MarkInactive(
                "No slot it serves is left: each is being emptied or was torn down since this provision was made.", by);
        }

        levels = [.. levels.Where(group => !byKey[group.Key].IsEnded)];

        if (levels.Count == 0)
        {
            gate.CompleteStep(Keys.Queue, new AwaitQueueReport(0, 0, Waited(gate)), by);
            WorkflowGraph.Advance(workflow, ran, by);
            return;
        }

        // Other work holds a level, or waits to build it after a level it holds. A provision made after this one waits
        // for it, so it is no reason to wait.
        var busy = new List<string>();

        foreach (var group in levels)
        {
            if ((await executions.ListOpenAtAsync(group.RequireInstance().Id, ct)).Any(open =>
                    open.WorkflowId != workflow.Id && (open.HoldsInstance || !queued.Contains(open.WorkflowId))))
            {
                busy.Add(group.Level == InstanceType.Foundation ? "the foundation" : $"slot '{group.SlotName}'");
            }
        }

        if (busy.Count > 0)
        {
            gate.WaitStep(
                Keys.Queue, $"Waits for other work at {string.Join(" and ", busy)}.", by, new AwaitQueueReport(0, busy.Count));
            return;
        }

        // Asked for now rather than when it was made, so a provision waiting its turn shows no drift before it builds.
        var foundation = await FoundationInstanceResolver.EnsureAsync(environment, version, instances, by, ct);

        foreach (var slot in slots)
            EnvironmentProvision.AskFor(version, version.FindSlot(slot.SlotName)!, slot, instances, by);

        // Slots stand on a foundation that is already what this version asks for, so it is not built again. With no
        // slot level the foundation is the whole build, and a publish plans it even so: the plan says whether the
        // account still matches.
        var hasSlotLevel = workflow.InstanceStepGroups.Any(group => group.Level == InstanceType.Slot);

        if (hasSlotLevel
            && levels.FirstOrDefault(group => group.Level == InstanceType.Foundation) is { } foundationGroup
            && EnvironmentLevelRecorder.FoundationStands(environment, version, foundation))
        {
            byKey[foundationGroup.Key].MarkInactive(
                $"Unchanged: the foundation already stands as version {version.VersionTag} asks.", by);

            if (!foundation.Observed.Matches(foundation.Desired))
            {
                foundation.RecordObservedState(
                    EnvironmentObservedState.FoundationBuilt(version, foundation.Desired), DateTimeOffset.UtcNow, by);
                instances.Update(foundation);
            }

            foreach (var slot in slots)
                EnvironmentLevelRecorder.CarryFoundationOutputs(slot, foundation, instances, by);

            levels = [.. levels.Where(group => group != foundationGroup)];
        }

        // Its turn: each level's policy step asks before-deploy policy of its own plan.
        gate.CompleteStep(Keys.Queue, new AwaitQueueReport(0, 0, Waited(gate)), by);

        // Reached in the same save that found them free, so nothing else takes them in between.
        WorkflowGraph.Advance(workflow, ran, by);
    }

    /// <summary>
    /// Whether the queue step waited before its turn came, so its report can say the turn came at once.
    /// </summary>
    private static bool Waited(GroupExecution gate) => gate.FindStep(Keys.Queue) is { Status: StepStatus.Waiting };
}

// ── Triggers ──

/// <summary>Makes the provision a published environment version asks for, in this service.</summary>
/// <remarks>
/// This service handles the trigger itself, as it does a release's progress, because the work is this service reading
/// its own state and deciding. The trigger is partitioned by the environment, so versions published close together are
/// provisioned in the order they were published.
/// </remarks>
internal sealed class ProvisionEnvironmentVersionTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.ProvisionEnvironmentVersion;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (ProvisionEnvironmentVersionRequest)argument;

        acting.TurnOn();

        await mediator.Send(
            new ProvisionEnvironmentVersionCommand(request.EnvironmentId, request.VersionId), cancellationToken);
    }
}

/// <summary>
/// Looks at an environment's provisions waiting for their turn, then at the destinations of every release along a path.
/// A destination that waits for the environment to be built goes on once nothing is building it (ADR015).
/// </summary>
/// <remarks>
/// Both are sent here, because the same ending is a reason for both. When work on the environment ends, it frees what a
/// provision waits for. And a release into the environment waits for a provision to end.
/// </remarks>
internal sealed class ProvisionQueueTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.ProvisionQueue;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (ProvisionQueueRequest)argument;

        acting.TurnOn();

        await mediator.Send(new PassProvisionQueueCommand(request.EnvironmentId), cancellationToken);
        await mediator.Send(new PassReleaseDestinationsCommand(), cancellationToken);
    }
}
