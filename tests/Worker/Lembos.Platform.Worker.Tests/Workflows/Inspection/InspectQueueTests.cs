using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.Inspection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.Inspection;

/// <summary>
/// That an inspect is started where the Orchestrator starts it, and read where a check of the same source is answered:
/// on each fleet's check queue, beside its runs rather than behind them (ADR018).
/// </summary>
/// <remarks>
/// Asserted on the host's own composition, because the failure is one of wiring and has no error of its own: an inspect
/// nothing serves leaves its reading pending, and an import waiting on it waits for ever.
/// </remarks>
[TestClass]
public sealed class InspectQueueTests
{
    private static readonly (string Runs, string Checks)[] Fleets =
    [
        (PlatformWorkflows.ModuleExecutionQueue, PlatformWorkflows.ModuleCheckQueue),
        (PlatformWorkflows.HelmExecutionQueue, PlatformWorkflows.HelmCheckQueue)
    ];

    /// <summary>The options the host's worker for <paramref name="queue"/> starts with.</summary>
    private static TemporalWorkerServiceOptions Options(PlatformWorkerFactory factory, string queue) =>
        factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(queue, new ServiceCollection()).ConfigureOptions().Name);

    private static bool Serves(TemporalWorkerServiceOptions options, string activity) =>
        options.Activities.Any(definition => definition.Name == activity);

    // Why: the Orchestrator starts an attempt by the workflow type's name, on the tool-neutral queue. A worker that served
    // the inspect under another name, or not there, would leave every reading's steps pending, and its attempt running,
    // with no error anywhere.
    [TestMethod]
    public void TheExecutionQueue_RunsTheInspect_UnderTheNameTheOrchestratorStartsItBy()
    {
        using var factory = new PlatformWorkerFactory();
        var options = Options(factory, PlatformWorkflows.ExecutionQueue);

        Assert.IsTrue(options.Workflows.Any(workflow => workflow.Name == PlatformWorkflows.Inspect));

        foreach (var activity in new[]
                 {
                     InspectActivityNames.Route,
                     WorkflowStepActivityNames.PassSteps,
                     WorkflowStepActivityNames.FailSteps,
                     WorkflowStepActivityNames.SettleSteps
                 })
        {
            Assert.IsTrue(Serves(options, activity), activity);
        }

        Assert.IsFalse(Serves(options, InspectActivityNames.Read), "The reading needs the fleet's network and credential.");
    }

    // Why: the reading fetches as the fleet that would run the level, and the router sends it to either tool's check
    // queue. One that nothing serves holds every reading of its tool's levels; a run queue serving it would answer the
    // ones that landed there — behind its runs — and hide the misrouting.
    [TestMethod]
    public void TheReading_IsServedOnBothCheckQueues_AndOnNoRunQueue()
    {
        using var factory = new PlatformWorkerFactory();

        foreach (var (runQueue, checkQueue) in Fleets)
        {
            Assert.IsTrue(Serves(Options(factory, checkQueue), InspectActivityNames.Read), checkQueue);
            Assert.IsFalse(Serves(Options(factory, runQueue), InspectActivityNames.Read), runQueue);
        }
    }
}
