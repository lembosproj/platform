using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Tears down a component's or a resource's placement in one slot. It makes a teardown workflow that destroys what
/// stands there and ends the placement (ADR005, ADR012).
/// </summary>
/// <remarks>
/// <para>Returns the id of the workflow.</para>
/// <para>
/// <b>A resource cannot be destroyed by a declaration that stopped mentioning it.</b> Its retention is read from the
/// spec version that placed it. A resource that no spec placed has the safe default: protected. Deletion protection
/// refuses the request. A component still standing beside it that depends on it also refuses the request. A grace
/// delays the destroy, so a teardown asked for by mistake can be cancelled; where nothing ever stood there is none,
/// and a person may skip it (<see cref="SkipGraceCommand"/>). A component's retention is not read, because what a
/// component's teardown removes is pods.
/// </para>
/// <para>
/// <b>Decommission policy is judged now</b>, once (ADR006). A verdict that blocks refuses the request. From here on,
/// the placement is being torn down. If the workflow is cancelled, or a person says no, before the destroy starts, the
/// placement is kept.
/// </para>
/// </remarks>
/// <param name="Id">The placement: a component's or a resource's workload instance.</param>
/// <param name="Reason">Why the placement is torn down, in a sentence that the workflow and the audit log keep.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record TearDownWorkloadInstanceCommand(Guid Id, string Reason) : ICommand<TearDownWorkloadInstanceCommand>;

internal sealed class TearDownWorkloadInstanceCommandHandler(
    IWorkloadInstanceRepository workloadInstances,
    TeardownRequestCheck check,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal) : IRequestHandler<TearDownWorkloadInstanceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(TearDownWorkloadInstanceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await workloadInstances.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", request.Id);

        var name = await check.NameOfReachableAsync(instance, cancellationToken);

        var (refusal, group) = await check.CheckAsync(instance, name, cancellationToken);

        if (refusal is not null)
            throw new OrchestratorDomainException(refusal);

        var workflow = await starter.MakeApplyAsync(
            TeardownWorkflow.For(instance.SubjectRef, [group!], request.Reason, actorId), actorId, cancellationToken);

        instance.StartTerminating(workflow.Reason, actorId);
        workloadInstances.Update(instance);

        return workflow.Id;
    }
}

/// <summary>
/// Whether a person who asks now may tear a placement down, and the group that would tear it down. The request and the
/// instance page that offers it both use this one check, so the page offers only what the request accepts.
/// </summary>
/// <remarks>
/// Decommission policy is not asked here. It is judged once, as the teardown is made (ADR006). A verdict that asks
/// people to approve does not refuse the request.
/// </remarks>
internal sealed class TeardownRequestCheck(
    IWorkloadInstanceReader workloadInstances,
    IComponentReader components,
    IResourceReader resources,
    IInstanceSpecReader specs,
    IBlueprintReader blueprints,
    IGroupExecutionReader executions,
    IStateFileReader stateFiles,
    IOwnershipGuard ownership)
{
    /// <summary>The subject's name, once it is checked that the caller reaches it.</summary>
    internal async ValueTask<string> NameOfReachableAsync(WorkloadInstance instance, CancellationToken ct)
    {
        var (ownerId, name) = instance.Type switch
        {
            InstanceType.Component => await components.GetAsync(instance.SubjectRef.Id, ct) is { } component
                ? (component.OwnerId, component.Name.ToString())
                : throw new NotFoundException("Component", instance.SubjectRef.Id),
            _ => await resources.GetAsync(instance.SubjectRef.Id, ct) is { } resource
                ? (resource.OwnerId, resource.Name.ToString())
                : throw new NotFoundException("Resource", instance.SubjectRef.Id)
        };

        await ownership.EnsureReachesAsync(ownerId, name, ct);
        return name;
    }

    /// <summary>
    /// Why <paramref name="instance"/> may not be torn down now, or the group that would tear it down.
    /// </summary>
    /// <param name="name">The subject's name, as it appears in a refusal.</param>
    internal async ValueTask<(string? Refusal, TeardownStepGroup? Group)> CheckAsync(
        WorkloadInstance instance,
        string name,
        CancellationToken ct)
    {
        if (instance.Lifecycle is InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown)
            return ($"'{name}' in slot '{instance.SlotName}' is already {instance.Lifecycle.ToString().ToLowerInvariant()}.", null);

        var retention = instance.Type == InstanceType.Resource
            ? await TeardownCheck.RetentionOfAsync(instance, specs, ct)
            : null;

        if (await TeardownCheck.RefusalAsync(instance, name, retention, workloadInstances, components, ct) is { } refused)
            return (refused, null);

        // What stands is what is destroyed: the versions and tool it was built with, or what is asked for where nothing
        // was ever built.
        var standing = instance.Deployment;
        var blueprintVersionRef = standing?.BlueprintVersionRef ?? instance.Desired.BlueprintVersionRef;
        var blueprintVersion = await blueprints.GetVersionByIdAsync(blueprintVersionRef.Id, ct)
            ?? throw new NotFoundException("BlueprintVersion", blueprintVersionRef.Id);
        var tool = standing?.ToolType ?? BlueprintToolResolver.TypeOf(blueprintVersion);

        // A snapshot asked for first is the blueprint's to take. One that cannot be told to take it would destroy the
        // data without one.
        if (retention is { SnapshotBeforeDecommission: true } && !blueprintVersion.ReadsSnapshotBeforeDestroy)
        {
            return ($"Retention asks for a snapshot before '{name}' is destroyed, and blueprint version "
                    + $"'{blueprintVersion.VersionTag}' does not say how to take one: no input reads "
                    + $"{BlueprintVersion.SnapshotBeforeDestroy}. Publish a version that does, or a retention without it.", null);
        }

        var group = new TeardownStepGroup(
            instance.Type,
            instance.ToRef(),
            instance.EnvironmentRef,
            instance.SlotName,
            tool,
            blueprintVersionRef,
            standing?.EnvironmentVersionRef ?? instance.Desired.EnvironmentVersionRef,
            standing?.SpecVersionRef ?? instance.Desired.InstanceSpecVersionRef,
            instance.GraceBeforeDestroy(retention, await KeptState.HoldsNothingAsync(instance, stateFiles, ct)),
            retention?.SnapshotBeforeDecommission == true);

        return await InstanceWorkflowStarter.RefusalAtAsync(executions, instance.Id, $"'{name}' in slot '{instance.SlotName}'", ct)
            is { } busy
            ? (busy, null)
            : (null, group);
    }
}

/// <summary>
/// Whether a placement may be torn down: what its retention allows, and whether anything still standing depends on it.
/// Every teardown uses this one check, so a request and a release's departure refuse the same things.
/// </summary>
internal static class TeardownCheck
{
    /// <summary>
    /// What may be done to a resource's placement: the retention of the spec version that placed it, or the safe
    /// default where nothing placed it. A resource that nobody declared retention for may not be destroyed.
    /// </summary>
    internal static async ValueTask<RetentionPolicy> RetentionOfAsync(
        WorkloadInstance instance,
        IInstanceSpecReader specs,
        CancellationToken ct) =>
        instance.Desired.InstanceSpecVersionRef is { } placedBy
        && await specs.GetVersionByIdAsync(placedBy.Id, ct) is { Retention: { } declared }
            ? declared
            : RetentionPolicy.Protected;

    /// <summary>Why <paramref name="instance"/> may not be torn down. Null when it may.</summary>
    /// <param name="retention">A resource's retention. Null for a component, whose retention is not read.</param>
    internal static async ValueTask<string?> RefusalAsync(
        WorkloadInstance instance,
        string name,
        RetentionPolicy? retention,
        IWorkloadInstanceReader workloadInstances,
        IComponentReader components,
        CancellationToken ct)
    {
        if (retention is { PermitsDecommission: false })
        {
            return $"'{name}' in '{instance.SlotName}' is deletion-protected by "
                   + (instance.Desired.InstanceSpecVersionRef is null
                       ? "default: no spec version placed it, and a resource nobody declared retention for may not be destroyed. "
                       : "the retention of the spec version that placed it. ")
                   + "Publish a spec version whose retention permits deletion, and apply it here, first.";
        }

        if (instance.Type != InstanceType.Resource)
            return null;

        // Nothing cascades: a consumer still standing beside it would fail its next rollout on what it reads.
        var dependents = await DependentsStandingAsync(instance, workloadInstances, components, ct);

        return dependents.Count == 0
            ? null
            : $"{string.Join(", ", dependents)} still stand{(dependents.Count == 1 ? "s" : "")} in '{instance.SlotName}' and "
              + $"depend{(dependents.Count == 1 ? "s" : "")} on '{name}'. Take them away first: nothing cascades, and a "
              + "consumer's next rollout would fail on what it reads.";
    }

    /// <summary>
    /// The components still standing in the same slot that depend on a resource. They are the consumers whose next
    /// rollout would fail on the outputs they read, and that is why they refuse the resource's teardown.
    /// </summary>
    internal static async ValueTask<IReadOnlyList<string>> DependentsStandingAsync(
        WorkloadInstance instance,
        IWorkloadInstanceReader workloadInstances,
        IComponentReader components,
        CancellationToken ct)
    {
        var standing = (await workloadInstances.GetByEnvironmentAsync(instance.EnvironmentRef.Id, ct))
            .Where(candidate => candidate.Type == InstanceType.Component
                                && string.Equals(candidate.SlotName, instance.SlotName, StringComparison.Ordinal)
                                && candidate.Lifecycle is not (InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown))
            .Select(candidate => candidate.SubjectRef.Id)
            .ToList();

        if (standing.Count == 0)
            return [];

        return
        [
            .. (await components.FindByIdsAsync(standing, ct))
                .Where(component => component.Dependencies.Any(dependency => dependency.Target == instance.SubjectRef))
                .Select(component => component.Name.ToString())
        ];
    }

    /// <summary>
    /// Keeps what a teardown or a drain left untouched. When the attempt was cancelled, a person said no, or a newer
    /// release took over before a destroy started, nothing was taken away. The placement reads as standing again. The
    /// slot is schedulable again.
    /// </summary>
    internal static async ValueTask KeepUntouchedAsync(
        InstanceWorkflow workflow,
        AttemptStatus ended,
        IReadOnlyList<GroupExecution> ran,
        IWorkloadInstanceRepository workloadInstances,
        IEnvironmentInstanceRepository environmentInstances,
        Guid? byId,
        CancellationToken ct)
    {
        if (ended is not (AttemptStatus.Cancelled or AttemptStatus.Rejected or AttemptStatus.Superseded))
            return;

        foreach (var drain in workflow.DrainStepGroups)
        {
            var level = workflow.InstanceStepGroups.FirstOrDefault(group => group.InstanceRef == drain.SlotRef);
            var destroyed = level is not null
                            && ran.FirstOrDefault(candidate => candidate.GroupKey == level.Key)?.FindStep(level.ChangingStep)
                                is { StartedAt: not null };

            if (!destroyed
                && await environmentInstances.GetAsync(drain.SlotRef.Id, ct) is
                { State: SlotStatus.Draining, Lifecycle: InstanceLifecycle.Pending or InstanceLifecycle.Live } slot)
            {
                slot.Uncordon(byId);
                environmentInstances.Update(slot);
            }
        }

        foreach (var group in workflow.InstanceStepGroups)
        {
            var execution = ran.FirstOrDefault(candidate => candidate.GroupKey == group.Key);

            if (execution is not { Status: StepStatus.Cancelled or StepStatus.Rejected or StepStatus.Superseded }
                || execution.FindStep(group.ChangingStep) is not { StartedAt: null })
            {
                continue;
            }

            if (group is TeardownStepGroup { Level: InstanceType.Component or InstanceType.Resource, InstanceRef: { } placed }
                && await workloadInstances.GetAsync(placed.Id, ct) is { Lifecycle: InstanceLifecycle.TearingDown } placement)
            {
                placement.Keep(byId);
                workloadInstances.Update(placement);
            }
        }
    }
}

/// <summary>
/// Ends the instance of a teardown step group once what stood there is gone. What stood there ends as decommissioned,
/// the placement is terminated, and the Terraform state that the platform kept for it is deleted (ADR012).
/// </summary>
/// <remarks>
/// <b>The Orchestrator's step, after the destroy.</b> The worker sends it once the destroy or the uninstall has passed,
/// or was skipped because nothing was left to destroy. State kept anywhere else, such as a bucket that the account
/// owns, belongs to the account and is left there.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record DecommissionInstanceCommand(Guid GroupExecutionId, string StepKey) : ICommand<DecommissionInstanceCommand>;

internal sealed class DecommissionInstanceCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IWorkloadInstanceRepository workloadInstances,
    IEnvironmentInstanceRepository environmentInstances,
    IExecutionTargetRepository targets,
    IStateFileRepository stateFiles,
    IStateObjectStore stateObjects,
    ICurrentPrincipal principal) : IRequestHandler<DecommissionInstanceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DecommissionInstanceCommand request, CancellationToken cancellationToken)
    {
        var step = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);
        var execution = step.Execution;
        var by = principal.PrincipalId;

        if (execution.FindStep(request.StepKey) is { IsEnded: true })
            return execution.Id;

        if (step.RequireGroup() is not TeardownStepGroup group || request.StepKey != group.ReadingStep)
            throw new OrchestratorDomainException($"Step '{request.StepKey}' ends no instance.");

        var endedBy = EntityRef.To(AutomationEntityTypes.GroupExecution, execution.Id);

        switch (group.Level)
        {
            case InstanceType.Slot when await environmentInstances.GetAsync(group.RequireInstance().Id, cancellationToken) is { } slot:
                await SlotTeardown.EndAsync(slot, endedBy, environmentInstances, targets, by, cancellationToken);
                break;
            case InstanceType.Foundation
                when await environmentInstances.GetFoundationAsync(group.EnvironmentRef.Id, cancellationToken) is { } foundation:
                await SlotTeardown.EndFoundationAsync(foundation, endedBy, environmentInstances, targets, by, cancellationToken);
                break;
            case InstanceType.Component or InstanceType.Resource
                when await workloadInstances.GetAsync(group.RequireInstance().Id, cancellationToken) is { } placement:
                placement.Decommission(endedBy, DateTimeOffset.UtcNow, by);
                placement.CompleteTermination(by);
                workloadInstances.Update(placement);
                break;
        }

        var deleted = 0;

        if (InstanceStepContext.ResolvedConfiguration(execution)?.ToolContext is ModuleContext { State: PlatformState } module
            && await stateFiles.GetByAddressAsync(module.StateAddress, cancellationToken) is { } kept)
        {
            foreach (var version in kept.Versions)
                await stateObjects.DeleteAsync(version.ObjectKey, cancellationToken);

            deleted = kept.Versions.Count;
            stateFiles.Remove(kept);
        }

        execution.CompleteStep(request.StepKey, new DecommissionReport(deleted), by);
        return execution.Id;
    }
}

/// <summary>
/// Ends a teardown step group's grace once the grace time is over. When the grace passes, the worker starts the group's
/// plan half.
/// </summary>
/// <remarks>
/// It is sent when the group is reached, and it is not run before the grace ends. A group cancelled in the meantime has
/// nothing left to wait for, so the command changes nothing.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record PassGraceCommand(Guid GroupExecutionId) : ICommand<PassGraceCommand>;

internal sealed class PassGraceCommandHandler(
    IGroupExecutionRepository executions,
    TimeProvider clock,
    ICurrentPrincipal principal) : IRequestHandler<PassGraceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PassGraceCommand request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.GroupExecutionId, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.GroupExecutionId);

        if (!execution.IsEnded)
            execution.PassGrace(clock.GetUtcNow(), principal.PrincipalId);

        return execution.Id;
    }
}

/// <summary>
/// Skips the grace a teardown waits out before it destroys a component's or a resource's placement, so the destroy is
/// planned now. The reason is kept on the step and in the audit log.
/// </summary>
/// <remarks>
/// <para>
/// Asked by whoever may tear the placement down: the same permission, and reach over the component or the resource
/// (ADR006). Decommission policy is still asked of the destroy, so a policy that asks for approval still holds
/// (ADR012).
/// </para>
/// <para>Returns the group execution's id. Asked again once the grace is skipped, it changes nothing.</para>
/// </remarks>
/// <param name="Id">The teardown's group execution that waits out the grace.</param>
/// <param name="Reason">Why the grace is skipped, in a sentence that the step and the audit log keep.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record SkipGraceCommand(Guid Id, string Reason) : ICommand<SkipGraceCommand>;

internal sealed class SkipGraceCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    SubjectRepositories subjects,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<SkipGraceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SkipGraceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var act = await StepGroupActContext.LoadAsync(request.Id, executions, workflows, subjects, ownership, cancellationToken);

        // Only a placement's teardown waits out a retention's grace; an environment's levels have none to skip.
        if (act.Group is not TeardownStepGroup { Level: InstanceType.Component or InstanceType.Resource })
            throw new OrchestratorDomainException($"Group '{act.Execution.GroupKey}' waits out no grace.");

        act.Execution.SkipGrace(request.Reason, actorId);
        return act.Execution.Id;
    }
}

/// <summary>Ends a teardown group's grace, in this service, once the trigger that waited for it is due.</summary>
internal sealed class PassGraceTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.PassGrace;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (PassGraceRequest)argument;

        acting.TurnOn();

        await mediator.Send(new PassGraceCommand(request.GroupExecutionId), cancellationToken);
    }
}
