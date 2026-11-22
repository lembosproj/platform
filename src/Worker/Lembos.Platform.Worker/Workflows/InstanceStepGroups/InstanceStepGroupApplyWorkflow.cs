using Lembos.Core.Execution;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>
/// Runs the apply half of one instance step group once its policy step passed (ADR012). The tool plans again and
/// applies only the approved plan, then reads what the instance published. Each of these is a step of the group.
/// </summary>
/// <remarks>
/// <b>It plans again</b>, because the approval can come days after the plan, and the plan file was on another machine.
/// The tool plans inside the changing step's transcript.
/// <para>
/// <b>Nothing to change still reads.</b> When the plan changed nothing, the Orchestrator skipped the change, and the
/// half still reads what the instance published. That reading records what is there.
/// </para>
/// <para>
/// <b>A step that ends under it stops it quietly.</b> A person can cancel the group while no step runs, which ends all
/// its steps at once. A person can also ask it to stop while a step runs, and its cancel workflow carries that out.
/// Either way, the half ends without ending any step itself.
/// </para>
/// </remarks>
[Workflow]
public class InstanceStepGroupApplyWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(InstanceStepGroupRequest request)
    {
        var route = await Workflow.ExecuteActivityAsync(
            (InstanceStepGroupRouting routing) => routing.RouteApplyAsync(request),
            InstanceStepGroupActivityOptions.Bookkeeping);

        if (route is null)
            return StepReasons.NothingToApply;

        var applied = await ApplyAsync(route);

        if (applied.Stopped)
            return applied.Summary;

        if (route.IsTeardown)
        {
            // Asked of the Orchestrator rather than done by the tool, and only once the change passed. A change that
            // did not pass leaves the instance standing, and the sweep ends this step as not reached.
            var notEnded = await Workflow.ExecuteActivityAsync(
                (InstanceStepGroupRouting routing) => routing.DecommissionAsync(route),
                InstanceStepGroupActivityOptions.Bookkeeping);

            if (notEnded is StepReasons.Ended or StepReasons.Stopping)
                return notEnded;

            if (notEnded is null)
                applied = applied with { Summary = $"{applied.Summary} The instance was ended." };
        }

        await InstanceStepGroupSteps.SweepAsync(route.ApplyHalf);

        return applied.Summary;
    }

    private static async Task<InstanceStepToolOutcome> ApplyAsync(InstanceStepGroupRoute route)
    {
        if (!route.ToolWorksInApplyHalf)
            return new InstanceStepToolOutcome(StepReasons.NothingToTakeAway);

        if (route.TaskQueue is not { } queue)
        {
            var why = route.Unrouted ?? StepReasons.Ended;
            await InstanceStepGroupSteps.FailFirstAsync(route.ApplyingSteps, why);
            return new InstanceStepToolOutcome(why);
        }

        try
        {
            return await InstanceStepGroupFleet.ApplyAsync(route, queue);
        }
        catch (Exception error) when (InstanceStepGroupSteps.IsCancel(error))
        {
            throw;
        }
        catch (ActivityFailureException failure)
        {
            // Failed here rather than in the activity, and only where the tool did not already fail a step saying why.
            var error = WorkflowStepRecorder.Describe(failure);
            await InstanceStepGroupSteps.FailFirstAsync(route.ApplyingSteps, error);
            return new InstanceStepToolOutcome(error);
        }
    }
}
