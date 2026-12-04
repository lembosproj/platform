using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>The retries and timeouts of the activities of an instance step group's halves and of its cancel.</summary>
internal static class InstanceStepGroupActivityOptions
{
    /// <summary>
    /// Reading the group, having the Orchestrator resolve and judge it, and ending the steps the work does not reach.
    /// </summary>
    /// <remarks>
    /// Retried for a few minutes, because nothing else ends these steps. When this work gives up, the group's attempt
    /// stays running, and nothing more is asked of its instance until the attempt ends.
    /// </remarks>
    public static readonly ActivityOptions Bookkeeping = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(1) }
    };

    /// <summary>The tool's work of either half, on the queue of the fleet that has the tool.</summary>
    /// <remarks>
    /// Not retried by Temporal (ADR012). The heartbeat lets the half notice within a minute that a worker died
    /// mid-step, and take the work up again (<see cref="ToolInterruption"/>).
    /// </remarks>
    public static ActivityOptions Tool(string taskQueue) => new()
    {
        TaskQueue = taskQueue,
        StartToCloseTimeout = TimeSpan.FromHours(1),
        HeartbeatTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 1 },
        CancellationType = ActivityCancellationType.WaitCancellationCompleted
    };

    /// <summary>Stopping a group's halves, waiting for them to close, and marking the group cancelled.</summary>
    /// <remarks>
    /// The timeout is as long as a group's tool work may take to stop, because the tool is given its grace period. The
    /// wait heartbeats, so a worker that dies mid-wait is noticed within a minute and the wait starts again.
    /// </remarks>
    public static readonly ActivityOptions Stop = new()
    {
        StartToCloseTimeout = TimeSpan.FromHours(1),
        HeartbeatTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };
}

/// <summary>
/// Runs the plan half of one instance step group (ADR012). The Orchestrator resolves its configuration, the fleet that
/// has the tool prepares the workspace and makes the plan or diff, and the Orchestrator judges the result by policy.
/// Each of these is a step of the group.
/// </summary>
/// <remarks>
/// <b>Started per group</b> by the trigger the Orchestrator writes when the group is reached. It is never started for
/// the gate, which runs nothing here.
/// <para>
/// The workspace and the plan, or the render and the diff, are one activity on the tool's fleet, because they share a
/// workspace that exists only on the machine that built it.
/// </para>
/// <para>
/// <b>It ends at the policy step</b>, and leaves a policy step that waits for people waiting. The apply half starts
/// once that step passes (<see cref="InstanceStepGroupApplyWorkflow"/>).
/// </para>
/// <para>
/// A last sweep ends whatever is left open: a step after one that did not pass, or a step whose ending was lost. The
/// attempt ends only once every step has ended.
/// </para>
/// <para>
/// Nothing in it changes the instance. Its state is read and locked, never written. Only the apply half puts right a
/// release that an interrupted rollout left pending.
/// </para>
/// </remarks>
[Workflow]
public class InstanceStepGroupPlanWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(InstanceStepGroupRequest request)
    {
        var route = await Workflow.ExecuteActivityAsync(
            (InstanceStepGroupRouting routing) => routing.RouteAsync(request),
            InstanceStepGroupActivityOptions.Bookkeeping);

        if (route is null)
            return StepReasons.Ended;

        var half = await PlanAsync(route);

        if (half.Stopped)
            return half.Summary;

        await InstanceStepGroupSteps.SweepAsync(route.SettledAfterPlanning(half.Policy));

        return half.Summary;
    }

    private static async Task<HalfEnd> PlanAsync(InstanceStepGroupRoute route)
    {
        var unresolved = await Workflow.ExecuteActivityAsync(
            (InstanceStepGroupRouting routing) => routing.ResolveAsync(route),
            InstanceStepGroupActivityOptions.Bookkeeping);

        if (unresolved is not null)
            return new HalfEnd(unresolved, Stopped: unresolved is StepReasons.Ended or StepReasons.Stopping);

        if (route.TaskQueue is not { } queue)
        {
            var why = route.Unrouted ?? StepReasons.Ended;
            await InstanceStepGroupSteps.FailFirstAsync(route.PlanningSteps, why);
            return new HalfEnd(why);
        }

        InstanceStepToolOutcome planned;

        try
        {
            planned = await InstanceStepGroupFleet.PlanAsync(route, queue);
        }
        catch (Exception error) when (InstanceStepGroupSteps.IsCancel(error))
        {
            throw;
        }
        catch (ActivityFailureException failure)
        {
            var error = WorkflowStepRecorder.Describe(failure);
            await InstanceStepGroupSteps.FailFirstAsync(route.PlanningSteps, error);
            return new HalfEnd(error);
        }

        if (planned.Stopped)
            return new HalfEnd(planned.Summary, Stopped: true);

        var policy = await Workflow.ExecuteActivityAsync(
            (InstanceStepGroupRouting routing) => routing.EvaluatePolicyAsync(route),
            InstanceStepGroupActivityOptions.Bookkeeping);

        return new HalfEnd(planned.Summary, Policy: policy);
    }

    /// <param name="Policy">
    /// The status of the group's policy step. When it passed or waits for people, the steps after it belong to the
    /// apply half. Null when policy was never asked.
    /// </param>
    /// <param name="Stopped">Whether the group ended, or was asked to stop, while the half ran.</param>
    private sealed record HalfEnd(string Summary, StepStatus? Policy = null, bool Stopped = false);
}

/// <summary>Sends an instance step group's tool work to the fleet that has the tool.</summary>
/// <remarks>
/// This is the only place where the group's tool changes what a half does. It chooses which activity runs on which
/// queue: the route names the queue, and the queue names the tool.
/// </remarks>
internal static class InstanceStepGroupFleet
{
    public static Task<InstanceStepToolOutcome> PlanAsync(InstanceStepGroupRoute route, string queue) =>
        RunAsync(route, () => queue switch
        {
            PlatformWorkflows.ModuleExecutionQueue => Workflow.ExecuteActivityAsync(
                (ModuleInstanceStepActivities activities) => activities.PlanAsync(route),
                InstanceStepGroupActivityOptions.Tool(queue)),

            PlatformWorkflows.HelmExecutionQueue => Workflow.ExecuteActivityAsync(
                (HelmInstanceStepActivities activities) => activities.PlanAsync(route),
                InstanceStepGroupActivityOptions.Tool(queue)),

            _ => throw Unserved(queue)
        });

    public static Task<InstanceStepToolOutcome> ApplyAsync(InstanceStepGroupRoute route, string queue) =>
        RunAsync(route, () => queue switch
        {
            PlatformWorkflows.ModuleExecutionQueue => Workflow.ExecuteActivityAsync(
                (ModuleInstanceStepActivities activities) => activities.ApplyAsync(route),
                InstanceStepGroupActivityOptions.Tool(queue)),

            PlatformWorkflows.HelmExecutionQueue => Workflow.ExecuteActivityAsync(
                (HelmInstanceStepActivities activities) => activities.ApplyAsync(route),
                InstanceStepGroupActivityOptions.Tool(queue)),

            _ => throw Unserved(queue)
        });

    private static ApplicationFailureException Unserved(string queue) =>
        new($"No instance step group activity is served on '{queue}'.", nonRetryable: true);

    /// <summary>Runs the tool's work, and runs it again when only a worker going away stopped it (ADR012).</summary>
    private static async Task<InstanceStepToolOutcome> RunAsync(
        InstanceStepGroupRoute route, Func<Task<InstanceStepToolOutcome>> once)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await once();
            }
            catch (ActivityFailureException error)
                when (attempt < ToolInterruption.MaxAttempts && ToolInterruption.Is(error))
            {
                Workflow.Logger.LogWarning(
                    "The tool work of instance step group {Group} was interrupted by its worker going away; trying "
                    + "again (attempt {Attempt}).",
                    route.Request.GroupExecutionId, attempt + 1);

                await Workflow.DelayAsync(ToolInterruption.RetryDelay(error));
            }
        }
    }
}

/// <summary>How both halves end the steps their work leaves open, and how they tell a cancel from a failure.</summary>
internal static class InstanceStepGroupSteps
{
    /// <summary>
    /// Records why the tool's work stopped on the first step it left open, unless the tool already failed a step and
    /// said why.
    /// </summary>
    public static Task FailFirstAsync(IReadOnlyList<WorkflowStep> steps, string error) =>
        Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.FailFirstAsync(steps, error),
            InstanceStepGroupActivityOptions.Bookkeeping);

    /// <summary>The last sweep: ends what the half left open, so the attempt can end.</summary>
    public static Task SweepAsync(IReadOnlyList<WorkflowStep> steps) =>
        Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.SettleAsync(steps, StepReasons.NotReached, StepReasons.LeftRunning),
            InstanceStepGroupActivityOptions.Bookkeeping);

    /// <summary>
    /// Whether the half is being cancelled by its group's cancel workflow (ADR012). The half then ends no step itself.
    /// The tool's step ended with what it printed, and the cancel workflow marks the group cancelled once the half
    /// closed.
    /// </summary>
    public static bool IsCancel(Exception error) =>
        TemporalException.IsCanceledException(error) || Workflow.CancellationToken.IsCancellationRequested;
}
