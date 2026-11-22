using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// That an instance step group's halves and its cancel are started where the Orchestrator starts them, and each tool's
/// work done where that tool runs — beside its runs, admitted as one.
/// </summary>
/// <remarks>
/// Asserted on the host's own composition, because the failure is one of wiring and has no error of its own: a half
/// nothing serves leaves its group's steps pending and its attempt running, and the instance is asked nothing more.
/// </remarks>
[TestClass]
public sealed class InstanceStepGroupQueueTests
{
    private static readonly string[] ToolActivities =
    [
        InstanceStepGroupActivityNames.ModulePlan,
        InstanceStepGroupActivityNames.ModuleApply,
        InstanceStepGroupActivityNames.HelmPlan,
        InstanceStepGroupActivityNames.HelmApply
    ];

    private static TemporalWorkerServiceOptions Options(PlatformWorkerFactory factory, string queue) =>
        factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(queue, new ServiceCollection()).ConfigureOptions().Name);

    private static int Serves(TemporalWorkerServiceOptions options, string activity) =>
        options.Activities.Count(definition => definition.Name == activity);

    // Why: the Orchestrator's triggers start the halves and the cancel by the workflow type's name, on the tool-neutral
    // queue. Served under another name, or elsewhere, every group's steps would wait with no error anywhere.
    [TestMethod]
    public void TheExecutionQueue_RunsTheHalvesAndTheCancel_UnderTheNamesTheOrchestratorStartsThemBy()
    {
        using var factory = new PlatformWorkerFactory();
        var options = Options(factory, PlatformWorkflows.ExecutionQueue);

        foreach (var workflow in new[]
                 {
                     PlatformWorkflows.InstanceStepGroupPlan,
                     PlatformWorkflows.InstanceStepGroupApply,
                     PlatformWorkflows.InstanceStepGroupCancel
                 })
        {
            Assert.IsTrue(options.Workflows.Any(definition => definition.Name == workflow), workflow);
        }

        foreach (var activity in new[]
                 {
                     InstanceStepGroupActivityNames.Route,
                     InstanceStepGroupActivityNames.RouteApply,
                     InstanceStepGroupActivityNames.Resolve,
                     InstanceStepGroupActivityNames.EvaluatePolicy,
                     InstanceStepGroupActivityNames.Decommission,
                     InstanceStepGroupActivityNames.Cancel
                 })
        {
            Assert.AreEqual(1, Serves(options, activity), activity);
        }

        foreach (var activity in ToolActivities)
            Assert.AreEqual(0, Serves(options, activity), $"{activity} needs its tool's fleet.");
    }

    // Why: a check, an inspect and an instance step group end their steps with the same activities. A queue serves an
    // activity once; registered by each, the worker would refuse to start.
    [TestMethod]
    public void TheStepEndings_AreServedOnce_BesideTheWorkflowsThatShareThem()
    {
        using var factory = new PlatformWorkerFactory();
        var options = Options(factory, PlatformWorkflows.ExecutionQueue);

        foreach (var activity in new[]
                 {
                     WorkflowStepActivityNames.PassSteps,
                     WorkflowStepActivityNames.FailSteps,
                     WorkflowStepActivityNames.FailFirstStep,
                     WorkflowStepActivityNames.SettleSteps
                 })
        {
            Assert.AreEqual(1, Serves(options, activity), activity);
        }
    }

    // Why: each half sends its tool's work to that tool's run queue, where it is admitted as a run is. Served on a check
    // queue it would run outside the run admission, on the other tool's fleet it would find no binary, and not served
    // where it is sent it would wait for ever.
    [TestMethod]
    [DataRow(
        PlatformWorkflows.ModuleExecutionQueue,
        InstanceStepGroupActivityNames.ModulePlan,
        InstanceStepGroupActivityNames.ModuleApply)]
    [DataRow(
        PlatformWorkflows.HelmExecutionQueue,
        InstanceStepGroupActivityNames.HelmPlan,
        InstanceStepGroupActivityNames.HelmApply)]
    public void EachToolsWork_IsServedOnItsOwnRunQueue_AndNowhereElse(string queue, string plan, string apply)
    {
        using var factory = new PlatformWorkerFactory();

        foreach (var candidate in new[]
                 {
                     PlatformWorkflows.ModuleExecutionQueue,
                     PlatformWorkflows.HelmExecutionQueue,
                     PlatformWorkflows.ModuleCheckQueue,
                     PlatformWorkflows.HelmCheckQueue
                 })
        {
            var options = Options(factory, candidate);
            var expected = candidate == queue ? 1 : 0;

            Assert.AreEqual(expected, Serves(options, plan), $"{plan} on {candidate}");
            Assert.AreEqual(expected, Serves(options, apply), $"{apply} on {candidate}");
        }
    }
}
