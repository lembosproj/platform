using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>
/// An instance step group's tool work on the module fleet, with Terraform or OpenTofu (ADR012). The plan half prepares
/// the workspace and plans. The apply half plans again, applies and reads the outputs.
/// </summary>
/// <remarks>
/// Served on the module queue and admitted by its slots, because the work holds a workspace, the provider cache and a
/// session. It runs as the Execution Agent, which may open a session on a target the group resolved, and read and lock
/// its state. The Orchestrator lets it write the state only for a group that applies.
/// </remarks>
internal sealed class ModuleInstanceStepActivities(InstanceStepGroupExecutor halves, ModuleExecutor executor)
{
    /// <remarks>A drift check's plan half asks what changed outside the module in place of a plan.</remarks>
    [Activity(InstanceStepGroupActivityNames.ModulePlan)]
    public Task<InstanceStepToolOutcome> PlanAsync(InstanceStepGroupRoute route) =>
        InstanceStepToolActivity.RunAsync(ct => halves.PlanAsync<ModuleWorkContext>(
            route,
            async (context, step, token) => route.IsDriftCheck
                ? (await executor.CheckDriftAsync(context, step(StepKeys.Init), step(StepKeys.Drift)!, token)).Drifted.Count > 0
                : (await executor.PlanAsync(context, step(StepKeys.Init), step(StepKeys.Plan)!, token)).HasChanges,
            ct));

    [Activity(InstanceStepGroupActivityNames.ModuleApply)]
    public Task<InstanceStepToolOutcome> ApplyAsync(InstanceStepGroupRoute route) =>
        InstanceStepToolActivity.RunAsync(ct => halves.ApplyAsync<ModuleWorkContext>(
            route, executor.ApplyAsync, executor.DestroyAsync, ct));
}

/// <summary>
/// An instance step group's tool work on Helm's fleet (ADR012). The plan half prepares the workspace, renders and
/// diffs. The apply half diffs again, upgrades and reads the release status.
/// </summary>
/// <remarks>
/// Served on Helm's queue and admitted by its slots. Only the apply half may change the cluster. It puts right a
/// release that an interrupted rollout left pending, and the plan half only says what the apply will do about it.
/// </remarks>
internal sealed class HelmInstanceStepActivities(InstanceStepGroupExecutor halves, HelmExecutor executor)
{
    /// <remarks>A drift check compares what the release installed with the cluster, in place of a diff.</remarks>
    [Activity(InstanceStepGroupActivityNames.HelmPlan)]
    public Task<InstanceStepToolOutcome> PlanAsync(InstanceStepGroupRoute route) =>
        InstanceStepToolActivity.RunAsync(ct => halves.PlanAsync<HelmWorkContext>(
            route,
            async (context, step, token) => route.IsDriftCheck
                ? (await executor.CheckDriftAsync(context, step(StepKeys.Init), step(StepKeys.Drift)!, token)).Drifted.Count > 0
                : (await executor.PlanAsync(
                    context, step(StepKeys.Init), step(StepKeys.Render), step(StepKeys.Diff)!, token)).HasChanges,
            ct));

    [Activity(InstanceStepGroupActivityNames.HelmApply)]
    public Task<InstanceStepToolOutcome> ApplyAsync(InstanceStepGroupRoute route) =>
        InstanceStepToolActivity.RunAsync(ct => halves.ApplyAsync<HelmWorkContext>(
            route, executor.ApplyAsync, executor.UninstallAsync, ct));
}

/// <summary>What every instance step group tool activity does around its tool.</summary>
internal static class InstanceStepToolActivity
{
    /// <summary>Heartbeats for the work's whole length, and ends the half quietly when a step ended under it.</summary>
    /// <remarks>
    /// Nothing is left to end once a cancel stops the tool. The step it stopped already said so, and the Orchestrator
    /// cancelled the steps after it, or the group's cancel workflow does once nothing runs the group.
    /// </remarks>
    public static Task<InstanceStepToolOutcome> RunAsync(Func<CancellationToken, Task<InstanceStepToolOutcome>> work) =>
        ToolActivity.RunAsync(
            async ct =>
            {
                try
                {
                    return await work(ct);
                }
                catch (StepEndedException ended)
                {
                    return new InstanceStepToolOutcome(ended.Message, Stopped: true);
                }
            },
            cancelled: _ => Task.CompletedTask);
}
