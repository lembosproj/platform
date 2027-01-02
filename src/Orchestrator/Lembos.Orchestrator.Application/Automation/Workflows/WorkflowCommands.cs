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
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── What a workflow does next ──

/// <summary>
/// Decides what one attempt of a workflow does next once one of its groups ended. It reaches the groups whose earlier
/// groups have all passed, and cancels the groups whose earlier groups can no longer all pass. It ends the attempt when
/// its last group has ended: failed when a step failed, rejected when a person said no, superseded when a newer release
/// took over, cancelled when a person stopped a group, and succeeded otherwise.
/// </summary>
/// <remarks>
/// <para>
/// This runs here rather than in the command that ended the group. It reads every group of the attempt, and each group
/// is an aggregate of its own, written in parallel. So the workflow's trigger serialises the decision per workflow.
/// </para>
/// <para>
/// The requests of a connection check, and of an inspect, are closed in the same save that ends it. So a page that
/// reads again when it ends never finds an open request that nothing will answer (ADR018).
/// </para>
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record AdvanceWorkflowCommand(Guid WorkflowId, int Attempt) : ICommand<AdvanceWorkflowCommand>;

internal sealed class AdvanceWorkflowCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    CheckedSubjectResolver subjects,
    ISourceInterfaceRepository observations,
    IWorkloadInstanceRepository workloadInstances,
    IEnvironmentInstanceRepository environmentInstances,
    ICurrentPrincipal principal) : IRequestHandler<AdvanceWorkflowCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AdvanceWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await workflows.GetAsync(request.WorkflowId, cancellationToken)
            ?? throw new NotFoundException("Workflow", request.WorkflowId);

        if (workflow.FindAttempt(request.Attempt) is not { IsRunning: true })
            return workflow.Id;

        var ran = await executions.ListForAttemptAsync(workflow.Id, request.Attempt, cancellationToken);

        // The groups a group's end lets in are reached; those it shuts out are cancelled, and end with it.
        WorkflowGraph.Advance(workflow, ran, principal.PrincipalId);

        if (workflow is ReleaseWorkflow { ReachedProductionAt: null } release && DeployedInProduction(release, ran))
            release.MarkReachedProduction(principal.PrincipalId);

        if (ran.Count < workflow.Groups.Count || !ran.All(execution => execution.IsEnded))
            return workflow.Id;

        var (status, reason) = EndingOf(ran);
        workflow.EndAttempt(request.Attempt, status, reason, principal.PrincipalId);

        if (workflow is CheckConnectionWorkflow && await subjects.FindAsync(workflow.Subject, cancellationToken) is { } subject)
            subject.CloseRequests(workflow.CreatedAt);

        if (workflow is InspectWorkflow && await observations.GetByIdAsync(workflow.Subject.Id, cancellationToken) is { } observation)
        {
            observation.CloseReadRequests(workflow.CreatedAt);
            observations.Update(observation);
        }

        if (workflow is TeardownWorkflow or DrainWorkflow or ReleaseWorkflow { WalksPath: true })
        {
            await TeardownCheck.KeepUntouchedAsync(
                (InstanceWorkflow)workflow, status, ran, workloadInstances, environmentInstances, principal.PrincipalId,
                cancellationToken);
        }

        return workflow.Id;
    }

    /// <summary>
    /// Whether a release has deployed in a production environment: every deploy group in a production environment it
    /// entered has passed, and one of them ran.
    /// </summary>
    private static bool DeployedInProduction(ReleaseWorkflow release, IReadOnlyList<GroupExecution> ran) =>
        release.EntryGates
            .Where(destination => destination is { IsProduction: true, Leaves: false })
            .Select(destination => release.GroupsAt(destination)
                .OfType<ReleaseStepGroup>()
                .Select(group => ran.FirstOrDefault(execution => execution.GroupKey == group.Key))
                .ToList())
            .Any(groups => groups.Count > 0
                           && groups.All(execution => execution is { HasPassed: true })
                           && groups.Any(execution => execution!.Status == StepStatus.Succeeded));

    /// <summary>
    /// How an attempt ended, from its groups: failed where a step could not do its work, rejected where a person said
    /// no, superseded where a newer release took a destination over, cancelled where a person stopped a group, failed
    /// again where a group stopped though nobody cancelled it, and succeeded otherwise.
    /// </summary>
    /// <remarks>
    /// A group stopped by nobody did not finish its work, so the attempt is not a success. Read as one, a drift check
    /// whose only group had stopped said Succeeded with no finding, and offered no retry.
    /// </remarks>
    private static (AttemptStatus Status, string? Reason) EndingOf(IReadOnlyList<GroupExecution> ran)
    {
        string KeysOf(StepStatus status) =>
            string.Join(", ", ran.Where(execution => execution.Status == status).Select(execution => execution.GroupKey));

        return ran.Any(execution => execution.Status == StepStatus.Failed)
                ? (AttemptStatus.Failed, $"A step of {KeysOf(StepStatus.Failed)} could not do its work.")
            : ran.Any(execution => execution.Status == StepStatus.Rejected)
                ? (AttemptStatus.Rejected, $"A person said no at {KeysOf(StepStatus.Rejected)}.")
            : ran.Any(execution => execution.Status == StepStatus.Superseded)
                ? (AttemptStatus.Superseded, $"A newer release took over {KeysOf(StepStatus.Superseded)}.")
            : ran.Any(execution => execution.CancellationReason is not null)
                ? (AttemptStatus.Cancelled, $"A person stopped {string.Join(", ", ran.Where(execution => execution.CancellationReason is not null).Select(execution => execution.GroupKey))}.")
            : ran.Any(execution => execution.Status == StepStatus.Cancelled)
                ? (AttemptStatus.Failed, $"{KeysOf(StepStatus.Cancelled)} stopped before it finished, and nobody cancelled it.")
            : (AttemptStatus.Succeeded, null);
    }
}

// ── What people do to a group: approve, reject, cancel ──

/// <summary>
/// What a person's act on a group (approve, reject or cancel) works from: the group execution, its workflow and the
/// group. It is loaded only once the person reaches what the act is on (ADR006).
/// </summary>
internal sealed record StepGroupActContext(GroupExecution Execution, Workflow Workflow, InstanceStepGroup Group)
{
    /// <summary>
    /// The group execution <paramref name="id"/>, its workflow and its group. Acting on a group needs reach over its
    /// subject. A person acts only on a group that works on an instance.
    /// </summary>
    public static async ValueTask<StepGroupActContext> LoadAsync(
        Guid id,
        IGroupExecutionRepository executions,
        IWorkflowReader workflows,
        SubjectRepositories subjects,
        IOwnershipGuard ownership,
        CancellationToken ct)
    {
        var execution = await executions.GetAsync(id, ct) ?? throw new NotFoundException("GroupExecution", id);
        var workflow = await workflows.GetAsync(execution.WorkflowId, ct)
            ?? throw new NotFoundException("Workflow", execution.WorkflowId);

        var group = workflow.FindGroup(execution.GroupKey) as InstanceStepGroup
            ?? throw new OrchestratorDomainException($"Group '{execution.GroupKey}' works on no instance, so nobody acts on it.");

        await EnsureReachesAsync(workflow, group, subjects, ownership, ct);
        return new StepGroupActContext(execution, workflow, group);
    }

    /// <summary>
    /// Reach over what a group is about: the component or resource, or for one of an environment's levels, the slot's
    /// or the foundation's instance (ADR006).
    /// </summary>
    public static async ValueTask EnsureReachesAsync(
        Workflow workflow,
        InstanceStepGroup group,
        SubjectRepositories subjects,
        IOwnershipGuard ownership,
        CancellationToken ct)
    {
        switch (group.Level)
        {
            case InstanceType.Foundation:
                await SubjectReachCheck.EnsureReachesFoundationAsync(subjects.Instances, ownership, group.EnvironmentRef.Id, ct);
                break;
            case InstanceType.Slot:
                await SubjectReachCheck.EnsureReachesSlotAsync(subjects.Instances, ownership, group.RequireInstance().Id, ct);
                break;
            case InstanceType.Component:
                await SubjectReachCheck.EnsureReachesComponentAsync(subjects.Components, ownership, workflow.Subject.Id, ct);
                break;
            default:
                await SubjectReachCheck.EnsureReachesResourceAsync(subjects.Resources, ownership, workflow.Subject.Id, ct);
                break;
        }
    }
}

/// <summary>
/// A person decides at a policy step that waits for approvals. They agree or say no, for every policy they decide at
/// once (ADR006). The decider is the calling principal rather than a field. A caller who could name the approver could
/// name someone else, and the step asks for a second person.
/// </summary>
/// <remarks>
/// A no for any policy rejects the step, whatever the other decisions are, and nothing after it happens. The step keeps
/// the reason. Otherwise each agreement is recorded, and the step succeeds once every policy has what it asks for,
/// which starts the apply. The person who asked for the work never decides it, nobody agrees twice for one policy, and
/// each policy counts the people in its scope — the owning group, or it and the groups above it. A release's plan is
/// not agreed to while a freeze or a suspension holds it (ADR015).
/// </remarks>
/// <param name="Decisions">What was decided for each policy.</param>
/// <param name="Comment">Recorded with each agreement.</param>
/// <param name="Reason">Why the step is refused; required where any decision is <c>Reject</c>.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsApprove)]
public sealed record DecideWorkflowStepCommand(
    Guid GroupExecutionId,
    string StepKey,
    IReadOnlyList<PolicyDecisionInput> Decisions,
    string? Comment = null,
    string? Reason = null) : ICommand<DecideWorkflowStepCommand>;

/// <summary>What a person decided for one policy.</summary>
public sealed record PolicyDecisionInput(Guid PolicyId, [property: AcceptedValues(typeof(Lembos.Core.Automation.PolicyDecision))] string Decision);

internal sealed class DecideWorkflowStepCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    SubjectRepositories subjects,
    ReleaseHoldCheck holds,
    ApproverCheck approvers,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<DecideWorkflowStepCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DecideWorkflowStepCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var decisions = RequestMapping.ToDecisions(request.Decisions);
        var (execution, workflow, group) = await StepGroupActContext.LoadAsync(
            request.GroupExecutionId, executions, workflows, subjects, ownership, cancellationToken);

        // Decided already: a second press while the step ends is the ordinary case, and changes nothing.
        if (PolicyDecisions.AlreadyDecided(execution, request.StepKey, decisions))
            return execution.Id;

        // A release's plan is not agreed to while a freeze or a suspension holds it: the agreement would deploy the moment
        // it was lifted, on a decision taken before what it was held for was understood (ADR015).
        if (decisions.All(decision => decision.Agrees)
            && workflow is ReleaseWorkflow { WalksPath: true }
            && await holds.WhyAsync([workflow.Subject.Id], group.EnvironmentRef.Id, cancellationToken) is { } held)
        {
            throw new OrchestratorDomainException(held);
        }

        execution.Decide(
            request.StepKey,
            decisions,
            actorId,
            request.Comment,
            request.Reason,
            await approvers.StandingOfAsync(workflow, group, actorId, cancellationToken),
            workflow.FindAttempt(execution.Attempt)?.CreatedById);

        return execution.Id;
    }
}

/// <summary>What deciding at a policy step and at a destination's gate share.</summary>
internal static class PolicyDecisions
{
    /// <summary>
    /// Whether the step already ended as these decisions would end it. That is rejected where any says no, and passed
    /// where all agree.
    /// </summary>
    public static bool AlreadyDecided(
        GroupExecution execution, string stepKey, IReadOnlyList<(Guid PolicyId, bool Agrees)> decisions) =>
        execution.FindStep(stepKey)?.Status == (decisions.All(decision => decision.Agrees)
            ? StepStatus.Succeeded
            : StepStatus.Rejected);
}

/// <summary>
/// A person asks a group to stop (ADR012). A group where nothing runs, such as one waiting for approval, ends at once.
/// While a step runs, the worker is asked to stop its tool, and the step ends with what the tool printed.
/// </summary>
/// <param name="Reason">Why, in a sentence. Kept on the group whichever way it then ends.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsCancel)]
public sealed record CancelGroupExecutionCommand(Guid Id, string Reason) : ICommand<CancelGroupExecutionCommand>;

internal sealed class CancelGroupExecutionCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    SubjectRepositories subjects,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<CancelGroupExecutionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CancelGroupExecutionCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var execution = await executions.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.Id);
        var workflow = await workflows.GetAsync(execution.WorkflowId, cancellationToken)
            ?? throw new NotFoundException("Workflow", execution.WorkflowId);

        // A drain is stopped like a tool's group: reach over the slot it holds. Cancelled while it waits, the slot is
        // schedulable again once its workflow ends.
        switch (workflow.FindGroup(execution.GroupKey))
        {
            case InstanceStepGroup group:
                await StepGroupActContext.EnsureReachesAsync(workflow, group, subjects, ownership, cancellationToken);
                break;
            case DrainStepGroup drain:
                await SubjectReachCheck.EnsureReachesSlotAsync(subjects.Instances, ownership, drain.SlotRef.Id, cancellationToken);
                break;
            // A release stopped at a destination: reach over the component or resource it releases.
            case DestinationStepGroup when workflow is ReleaseWorkflow release:
                await DestinationActContext.EnsureReachesAsync(release, subjects, ownership, cancellationToken);
                break;
            // A provision waiting for its turn is stopped at its gate: reach over every level it would build.
            case GateStepGroup when workflow is InstanceWorkflow { IsQueued: true } queued:
                foreach (var level in queued.InstanceStepGroups)
                    await StepGroupActContext.EnsureReachesAsync(workflow, level, subjects, ownership, cancellationToken);
                break;
            default:
                throw new OrchestratorDomainException($"Group '{execution.GroupKey}' works on no instance, so nobody acts on it.");
        }

        // Ended already, or a stop is on its way. A second press while the tool stops is the ordinary case.
        if (execution.IsEnded && execution.Status == StepStatus.Cancelled)
            return execution.Id;

        execution.RequestCancel(request.Reason, actorId);
        return execution.Id;
    }
}

/// <summary>
/// Opens the next attempt of a workflow at instances, once the latest ended without succeeding (ADR012). A group that
/// passed is carried into it. Every other group runs again from its first step, so it plans, asks policy and waits for
/// approval again on its new plan. The gate is judged again.
/// </summary>
/// <remarks>
/// <para>
/// Refused while the latest attempt runs, after it succeeded, and while other work holds an instance it would run
/// again. Retrying asks reach over every instance the workflow works on.
/// </para>
/// <para>
/// A published environment version's provision waits for its turn again rather than being refused for busy levels, and
/// asks policy when its turn comes. It is refused once a later version is in force, which its own provision builds.
/// </para>
/// </remarks>
/// <param name="Adopt">
/// Resources the latest attempt found standing outside its tool's state, by address, to adopt: the next attempt imports
/// each by the ID its failed row named, and its plan shows the import for approval (ADR012).
/// </param>
/// <param name="Replace">
/// Resources to adopt as <paramref name="Adopt"/> does and then replace: the next attempt imports each and plans to
/// destroy it and make it again, for one a failed create may have left broken. An address is in one list, not both.
/// </param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record RetryWorkflowCommand(Guid Id, IReadOnlyList<string>? Adopt = null, IReadOnlyList<string>? Replace = null)
    : ICommand<RetryWorkflowCommand>;

internal sealed class RetryWorkflowCommandHandler(
    IWorkflowRepository workflows,
    IEnvironmentReader environments,
    SubjectRepositories subjects,
    IWorkloadInstanceReader workloadInstances,
    IStateFileReader stateFiles,
    RedeployCheck redeploy,
    IOwnershipGuard ownership,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal) : IRequestHandler<RetryWorkflowCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RetryWorkflowCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        if (await workflows.GetAsync(request.Id, cancellationToken) is not InstanceWorkflow workflow)
        {
            throw new OrchestratorDomainException(
                "Only work at instances is retried this way. A check or a reading is asked for again on what it is about.");
        }

        foreach (var group in workflow.InstanceStepGroups)
            await StepGroupActContext.EnsureReachesAsync(workflow, group, subjects, ownership, cancellationToken);

        // A published version's provision builds that version over what stands. Once a later version is in force, its
        // own provision builds that, and retrying this one would build the older version over it.
        if (workflow is ProvisionWorkflow { BuildsVersion: { } built }
            && await environments.GetAsync(workflow.Subject.Id, cancellationToken) is { } environment
            && environment.EffectiveVersion is { } inForce
            && inForce.Id != built.Id)
        {
            throw new OrchestratorDomainException(
                $"Version {environment.FindVersion(built.Id)?.VersionTag ?? built.Id.ToString()} of '{environment.Name}' is "
                + $"no longer in force: {inForce.VersionTag} is, and its own provision builds it. Publish again to build "
                + "it once more.");
        }

        if (workflow is ReleaseWorkflow { Redeploys: true } redeployed
            && await redeploy.RetryRefusalAsync(redeployed, cancellationToken) is { } refusal)
        {
            throw new OrchestratorDomainException(refusal);
        }

        // A teardown goes on only for placements still being torn down. One kept, because nothing was taken away
        // before the teardown stopped, stands again: taking it away is a new request, with its reason.
        if (workflow is TeardownWorkflow)
        {
            foreach (var group in workflow.InstanceStepGroups)
            {
                if (await workloadInstances.GetAsync(group.RequireInstance().Id, cancellationToken) is { Lifecycle: not InstanceLifecycle.TearingDown } kept)
                {
                    throw new OrchestratorDomainException(
                        $"The placement in slot '{group.SlotName}' is {kept.Lifecycle.ToString().ToLowerInvariant()}, not being "
                        + "torn down, so this teardown has nothing to go on with. Ask for a new teardown instead.");
                }
            }
        }

        // A destroy can finish and the step after it fail. What is torn down then holds nothing any more, so the retry
        // does not wait out the grace a second time.
        var emptied = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in workflow.InstanceStepGroups.OfType<TeardownStepGroup>())
        {
            if (group is { Grace: not null, InstanceRef: { } placed }
                && await workloadInstances.GetAsync(placed.Id, cancellationToken) is { } placement
                && await KeptState.HoldsNothingAsync(placement, stateFiles, cancellationToken))
            {
                emptied.Add(group.Key);
            }
        }

        await starter.RetryAsync(
            workflow,
            group => $"slot '{group.SlotName}'",
            actorId,
            cancellationToken,
            request.Adopt,
            request.Replace,
            emptied);

        return workflow.Id;
    }
}

/// <summary>
/// Records that a group a person asked to stop has stopped: the step that ran ends cancelled with what it printed, and
/// every step not yet ended is cancelled with it. Sent by the worker once the tool has stopped, or once nothing runs
/// the group any more.
/// </summary>
/// <remarks>
/// A group that already ended is left alone: what it did before the stop reached it describes it better than a cancel.
/// </remarks>
/// <param name="StepKey">The step that ran when the stop came; null when none did.</param>
/// <param name="Output">What that step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record MarkGroupCancelledCommand(Guid GroupExecutionId, string? StepKey = null, string? Output = null)
    : ICommand<MarkGroupCancelledCommand>;

internal sealed class MarkGroupCancelledCommandHandler(
    IGroupExecutionRepository executions,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<MarkGroupCancelledCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(MarkGroupCancelledCommand request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.GroupExecutionId, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.GroupExecutionId);

        if (execution.IsEnded)
            return execution.Id;

        if (request.StepKey is { } stepKey && execution.FindStep(stepKey) is { IsEnded: false } running)
            await transcripts.SealAsync(execution, running, request.Output, principal.PrincipalId, cancellationToken);

        execution.Cancel(
            execution.CancellationReason is { } reason ? $"Cancelled: {reason}" : "Cancelled.",
            principal.PrincipalId);

        return execution.Id;
    }
}

// ── A group whose workflow was lost ──

/// <summary>
/// Settles a group execution that the liveness sweep found quiet, with nothing running it (ADR012). A step left running
/// fails, saying that its workflow ended without reporting, and a step never reached ends inactive. Where a person
/// asked the group to stop, the group ends cancelled instead, as they asked. A step left running keeps what it printed
/// as its transcript, so a reader sees how far it got.
/// </summary>
/// <remarks>
/// Refused where the group changed since it was listed. Something wrote it, so something still runs it. A retry starts
/// a failed group again.
/// </remarks>
/// <param name="ExpectedConcurrencyToken">Its token when the sweep listed it.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record SettleQuietGroupExecutionCommand(Guid Id, long ExpectedConcurrencyToken)
    : ICommand<SettleQuietGroupExecutionCommand>;

internal sealed class SettleQuietGroupExecutionCommandHandler(
    IGroupExecutionRepository executions,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<SettleQuietGroupExecutionCommand, ValueTask<Guid>>
{
    /// <summary>The message a step left running fails with, once nothing runs it.</summary>
    public const string WorkflowEnded =
        "Its workflow ended without reporting. What it changed, if anything, reads as drift.";

    /// <summary>The message a step never reached ends with, once nothing will reach it.</summary>
    public const string NotReached = "Not reached: its workflow ended without reporting.";

    public async ValueTask<Guid> Handle(SettleQuietGroupExecutionCommand request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.Id);

        if (execution.IsEnded)
            return execution.Id;

        if (execution.ConcurrencyToken != request.ExpectedConcurrencyToken)
        {
            throw new OrchestratorDomainException(
                $"Group '{execution.GroupKey}' was written since it was found quiet, so something still runs it.");
        }

        var by = principal.PrincipalId;

        foreach (var running in execution.Steps.Where(step => step.Status == StepStatus.Running).ToList())
            await transcripts.SealAsync(execution, running, null, by, cancellationToken);

        if (execution.CancelRequestedAt is not null)
        {
            execution.Cancel(
                execution.CancellationReason is { } reason ? $"Cancelled: {reason}" : "Cancelled.", by);
            return execution.Id;
        }

        foreach (var step in execution.Steps.Where(step => !step.IsEnded).ToList())
        {
            if (step.Status == StepStatus.Pending)
                execution.MarkStepInactive(step.StepKey, NotReached, by);
            else
                execution.FailStep(step.StepKey, WorkflowEnded, by);
        }

        return execution.Id;
    }
}

// ── Triggers ──

/// <summary>Decides what a workflow's attempt does next, in this service, once one of its groups ended.</summary>
internal sealed class WorkflowProgressTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.WorkflowProgress;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (WorkflowProgressRequest)argument;

        acting.TurnOn();

        await mediator.Send(new AdvanceWorkflowCommand(request.WorkflowId, request.Attempt), cancellationToken);

        if (request is { ReleasedType: { } subjectType, ReleasedId: { } subjectId })
            await mediator.Send(new PassReleaseDestinationsCommand(subjectType, subjectId), cancellationToken);
    }
}
