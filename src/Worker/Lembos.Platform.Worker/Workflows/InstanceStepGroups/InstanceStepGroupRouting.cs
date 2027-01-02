using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

public static class InstanceStepGroupActivityNames
{
    public const string Route = "instance-step-group-route";
    public const string RouteApply = "instance-step-group-route-apply";
    public const string Resolve = "instance-step-group-resolve";
    public const string EvaluatePolicy = "instance-step-group-evaluate-policy";
    public const string Decommission = "instance-step-group-decommission";
    public const string ModulePlan = "instance-step-group-module-plan";
    public const string ModuleApply = "instance-step-group-module-apply";
    public const string HelmPlan = "instance-step-group-helm-plan";
    public const string HelmApply = "instance-step-group-helm-apply";
    public const string Cancel = "instance-step-group-cancel";
}

/// <summary>
/// The activities that read an instance step group and route its halves, and the Orchestrator's own steps: resolving
/// what the tool works from, judging the plan by policy and ending a teardown's instance (ADR012). They run on the
/// tool-neutral queue, because none of them needs a binary or a credential.
/// </summary>
/// <remarks>
/// <b>Each reads the group before it moves a step</b>, because activities run at least once (ADR007). A step that
/// already ended is left alone, so an activity that runs again after it moved its step does nothing.
/// </remarks>
internal sealed class InstanceStepGroupRouting(IOrchestratorInternalClient orchestrator)
{
    /// <summary>
    /// The group's steps and the fleet that plans its instance; null when its attempt or the group has ended, or a
    /// person asked it to stop.
    /// </summary>
    [Activity(InstanceStepGroupActivityNames.Route)]
    public async Task<InstanceStepGroupRoute?> RouteAsync(InstanceStepGroupRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        return Route(request, await orchestrator.ReadInstanceStepGroupAsync(request, ct));
    }

    /// <summary>
    /// The group's steps and the fleet that applies its instance; null when the apply half has nothing to do (see
    /// <see cref="InstanceStepGroupMoveResolver.ApplyMoveOf"/>).
    /// </summary>
    [Activity(InstanceStepGroupActivityNames.RouteApply)]
    public async Task<InstanceStepGroupRoute?> RouteApplyAsync(InstanceStepGroupRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var group = await orchestrator.ReadInstanceStepGroupAsync(request, ct);

        return InstanceStepGroupMoveResolver.ApplyMoveOf(group) == ApplyHalfMove.Stop ? null : Route(request, group);
    }

    /// <summary>
    /// What a half works on and where, from the group as it is now. Null when nothing is left to work on.
    /// </summary>
    /// <remarks>
    /// A group whose tool no fleet runs is still routed, so its first step is resolved and its workspace step says why
    /// nothing was done. A teardown's grace is left out, because the Orchestrator passed it before either half started.
    /// </remarks>
    internal static InstanceStepGroupRoute? Route(InstanceStepGroupRequest request, InstanceStepGroupSnapshot? group)
    {
        if (group is not { Running: true, IsStopping: false })
            return null;

        List<WorkflowStep> steps =
        [
            .. group.Steps
                .Where(step => step.StepKey != StepKeys.Grace)
                .Select(step => new WorkflowStep(
                    request.WorkflowId, request.Attempt, group.GroupExecutionId, group.GroupKey, step.StepKey))
        ];

        var queue = FleetOf(group.Tool);

        return new InstanceStepGroupRoute(
            request,
            steps,
            queue,
            queue is null ? StepReasons.NoFleet(group.Tool) : null,
            group.IsTeardown,
            ChangeIsLeft: group.Step(group.ChangingStep) is { } change && !change.Status.IsEnded(),
            IsDriftCheck: group.IsDriftCheck);
    }

    /// <summary>The queue of the fleet that has <paramref name="tool"/>; null for a tool no fleet runs.</summary>
    internal static string? FleetOf(BlueprintToolType tool) => tool switch
    {
        BlueprintToolType.Terraform or BlueprintToolType.OpenTofu => PlatformWorkflows.ModuleExecutionQueue,
        BlueprintToolType.Helm => PlatformWorkflows.HelmExecutionQueue,
        _ => null
    };

    /// <summary>
    /// Asks the Orchestrator to resolve what the group's tool works from, unless the resolve step already ended. When
    /// the Orchestrator refuses, the step fails with the reason.
    /// </summary>
    /// <returns>Why the group goes no further; null once it is resolved.</returns>
    [Activity(InstanceStepGroupActivityNames.Resolve)]
    public async Task<string?> ResolveAsync(InstanceStepGroupRoute route)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);

        if (group is { Running: true, IsStopping: false } && group.Step(StepKeys.Resolve) is { } resolve
            && !resolve.Status.IsEnded())
        {
            var resolved = await orchestrator.ResolveInstanceConfiguration.ExecuteAsync(
                new ResolveInstanceConfigurationInput
                {
                    GroupExecutionId = group.GroupExecutionId,
                    StepKey = StepKeys.Resolve
                },
                ct);

            resolved.EnsureNoErrors(data => data.ResolveInstanceConfiguration);

            group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);
        }

        return StepReasons.Unresolved(group);
    }

    /// <summary>
    /// Asks the Orchestrator to judge the plan by the policies of the group's policy step, once the plan passed. The
    /// Orchestrator records each verdict on the step (ADR006). When the plan did not pass, the policy step is left for
    /// the last sweep.
    /// </summary>
    /// <returns>The status of the policy step; null when the group or its policy step is gone.</returns>
    [Activity(InstanceStepGroupActivityNames.EvaluatePolicy)]
    public async Task<StepStatus?> EvaluatePolicyAsync(InstanceStepGroupRoute route)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);

        if (InstanceStepGroupMoveResolver.PolicyIsDue(group))
        {
            var evaluated = await orchestrator.EvaluateInstancePolicy.ExecuteAsync(
                new EvaluateInstancePolicyInput { GroupExecutionId = group.GroupExecutionId, StepKey = StepKeys.Policy },
                ct);

            evaluated.EnsureNoErrors(data => data.EvaluateInstancePolicy);

            group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);
        }

        return group?.Step(StepKeys.Policy)?.Status;
    }

    /// <summary>
    /// Asks the Orchestrator to end a teardown's instance once its change passed, unless it already did (see ADR012).
    /// </summary>
    /// <returns>Why the instance was not ended; null once it is.</returns>
    [Activity(InstanceStepGroupActivityNames.Decommission)]
    public async Task<string?> DecommissionAsync(InstanceStepGroupRoute route)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);

        if (!InstanceStepGroupMoveResolver.DecommissionIsDue(group))
            return StepReasons.NotDecommissioned(group);

        var decommissioned = await orchestrator.DecommissionInstance.ExecuteAsync(
            new DecommissionInstanceInput { GroupExecutionId = group.GroupExecutionId, StepKey = group.ReadingStep },
            ct);

        decommissioned.EnsureNoErrors(data => data.DecommissionInstance);

        return null;
    }
}

/// <summary>What one attempt of an instance step group's half works, and where.</summary>
/// <param name="Steps">The group's steps, in the order its workflow laid them out, except a teardown's grace.</param>
/// <param name="TaskQueue">The queue of the fleet that has the group's tool; null when no fleet runs it.</param>
/// <param name="Unrouted">Why no fleet works on the group.</param>
/// <param name="ChangeIsLeft">
/// Whether the step that changes the instance was still open when the group was routed. It is closed once the change
/// is done, or was skipped because there was nothing to change.
/// </param>
/// <param name="IsDriftCheck">
/// Whether the group is a drift check. Its plan half asks the tool what changed outside it, and no apply half follows.
/// </param>
public sealed record InstanceStepGroupRoute(
    InstanceStepGroupRequest Request,
    IReadOnlyList<WorkflowStep> Steps,
    string? TaskQueue,
    string? Unrouted = null,
    bool IsTeardown = false,
    bool ChangeIsLeft = false,
    bool IsDriftCheck = false)
{
    public WorkflowStep? Step(string stepKey) => Steps.FirstOrDefault(step => step.StepKey == stepKey);

    public IReadOnlyList<WorkflowStep> PlanHalf => [.. Steps.Where(step => StepKeys.IsInPlanHalf(step.StepKey))];

    /// <summary>The tool's steps in the plan half, in order. A failed tool activity leaves these steps open.</summary>
    public IReadOnlyList<WorkflowStep> PlanningSteps =>
        [.. PlanHalf.Where(step => !StepKeys.IsOrchestrators(step.StepKey))];

    /// <summary>
    /// The steps the plan half settles as it ends, given the status of its policy step. When policy passed or waits for
    /// people, the steps after it belong to the apply half, and a waiting policy step stays waiting. When it did not
    /// pass, nothing will reach the later steps, so every step is settled.
    /// </summary>
    internal IReadOnlyList<WorkflowStep> SettledAfterPlanning(StepStatus? policy) => policy switch
    {
        { } status when status.HasPassed() => PlanHalf,
        StepStatus.Waiting => [.. PlanHalf.Where(step => step.StepKey != StepKeys.Policy)],
        _ => Steps
    };

    public IReadOnlyList<WorkflowStep> ApplyHalf => [.. Steps.Where(step => StepKeys.IsInApplyHalf(step.StepKey))];

    /// <summary>The tool's steps in the apply half, in order. A failed tool activity leaves these steps open.</summary>
    public IReadOnlyList<WorkflowStep> ApplyingSteps =>
        [.. ApplyHalf.Where(step => !StepKeys.IsOrchestrators(step.StepKey))];

    /// <summary>
    /// Whether the apply half has work for the tool. A teardown's has none once its change was skipped or is done,
    /// because what is left, ending the instance, is the Orchestrator's.
    /// </summary>
    public bool ToolWorksInApplyHalf => !IsTeardown || ChangeIsLeft;
}

/// <summary>An instance step group's execution in one attempt, as the Orchestrator holds it now.</summary>
/// <param name="Running">Whether its attempt still runs and a step of the group has not ended yet.</param>
/// <param name="IsStopping">
/// Whether a person asked the group to stop while a step ran. The work in flight is stopped by the group's cancel
/// workflow, and no step is started after it.
/// </param>
/// <param name="Group">What the group was laid out with: its instance, its tool and its versions.</param>
/// <param name="IsPreview">
/// Whether the group is a draft version's preview. It only plans, changes nothing and writes no state.
/// </param>
/// <param name="IsDriftCheck">
/// Whether the group is a drift check. It asks its tool what changed outside it, changes nothing and writes no state.
/// </param>
/// <param name="Interruptions">
/// How many times a worker went away mid-step in this execution. Each time, the step was tried again in the attempt.
/// </param>
/// <param name="Imports">What a person adopted for this attempt, which its module imports before it plans.</param>
/// <param name="Redeploys">Whether the workflow redeploys the version in force at its one placement.</param>
internal sealed record InstanceStepGroupSnapshot(
    bool Running,
    bool IsStopping,
    IInstanceStepGroupFields Group,
    Guid GroupExecutionId,
    string GroupKey,
    int Interruptions,
    IReadOnlyList<IInstanceStepFields> Steps,
    bool IsPreview = false,
    bool IsDriftCheck = false,
    IReadOnlyList<ModuleImport>? Imports = null,
    bool Redeploys = false)
{
    public BlueprintToolType Tool => Group.Tool;

    public bool IsTeardown => Group is ITeardownStepGroupFields;

    public IReadOnlyList<string> PlanningSteps => StepKeys.PlanningOf(Tool, IsTeardown, IsDriftCheck);

    /// <summary>The step whose report the apply half must match. For a drift check, the drift step.</summary>
    public string PlanningStep => StepKeys.PlanningStepOf(Tool, IsDriftCheck);

    public string ChangingStep => StepKeys.ChangingStepOf(Tool, IsTeardown);

    public string ReadingStep => StepKeys.ReadingStepOf(Tool, IsTeardown);

    /// <summary>The tool's steps in the apply half. A teardown's tool works only on the change.</summary>
    public IReadOnlyList<string> ApplyingSteps => IsTeardown ? [ChangingStep] : [ChangingStep, ReadingStep];

    public IInstanceStepFields? Step(string stepKey) => Steps.FirstOrDefault(step => step.StepKey == stepKey);

    /// <summary>What its first step resolved its tool to work from; null until it has.</summary>
    public IResolvedConfigurationFields? Resolved =>
        Step(StepKeys.Resolve) is { Status: StepStatus.Succeeded, Report: IResolvedConfigurationFields resolved }
            ? resolved
            : null;

    /// <summary>
    /// Whether the tool still has a plan or diff to make: the group runs and was not asked to stop, what it works from
    /// is resolved, and no tool step before the plan ended without passing.
    /// </summary>
    public bool IsLeftToPlan =>
        Running && !IsStopping
        && Resolved is not null
        && Step(PlanningStep) is { } planning && !planning.Status.IsEnded()
        && PlanningSteps.All(key => Step(key) is { } step && (!step.Status.IsEnded() || step.Status.HasPassed()));

    /// <summary>
    /// The group the request names. Null when its attempt or its execution is gone, or the group works on no instance.
    /// </summary>
    public static InstanceStepGroupSnapshot? Of(
        InstanceStepGroupRequest request, IGetInstanceStepGroup_WorkflowAttempt? workflow)
    {
        if (workflow?.Executions.FirstOrDefault(execution => execution.Id == request.GroupExecutionId) is not { } execution
            || workflow.Groups.FirstOrDefault(candidate => candidate.Key == execution.GroupKey) is not { } laidOut
            || laidOut is not IInstanceStepGroupFields group)
        {
            return null;
        }

        var running =
            workflow.Attempts.Any(attempt => attempt.Sequence == request.Attempt && attempt.Status == AttemptStatus.Running)
            && execution.Steps.Any(step => !step.Status.IsEnded());

        return new InstanceStepGroupSnapshot(
            running, execution.IsStopping, group, execution.Id, execution.GroupKey, execution.Interruptions, execution.Steps,
            IsPreview: laidOut.Type == StepGroupType.Preview,
            IsDriftCheck: laidOut.Type == StepGroupType.DriftCheck,
            Imports: [.. execution.Imports.Select(import => new ModuleImport(import.Address, import.Id, import.Replace))],
            Redeploys: workflow is IRedeploysFields { Redeploys: true });
    }
}

internal static class InstanceStepGroupReader
{
    public static async Task<InstanceStepGroupSnapshot?> ReadInstanceStepGroupAsync(
        this IOrchestratorInternalClient orchestrator,
        InstanceStepGroupRequest request,
        CancellationToken ct)
    {
        var read = await orchestrator.GetInstanceStepGroup.ExecuteAsync(request.WorkflowId, request.Attempt, ct);
        read.EnsureNoErrors();

        return InstanceStepGroupSnapshot.Of(request, read.Data?.WorkflowAttempt);
    }

    public static Task<InstanceStepGroupSnapshot?> ReadInstanceStepGroupAsync(
        this IOrchestratorInternalClient orchestrator,
        WorkflowStep step,
        CancellationToken ct) =>
        orchestrator.ReadInstanceStepGroupAsync(
            new InstanceStepGroupRequest(step.WorkflowId, step.Attempt, step.GroupExecutionId), ct);
}
