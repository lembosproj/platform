using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting.Workers;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Tools.Execution.Capacity;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.Checks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// That a connection check is answered beside its fleet's runs rather than behind them (ADR018), while the runs still
/// count against the worker's ceiling (ADR012).
/// </summary>
/// <remarks>
/// Asserted on the host's own composition, because the failure is one of wiring and has no error of its own: a check
/// routed to a tool's queue, or a check queue given the run admission, still answers — once the run in front of it
/// has finished.
/// </remarks>
[TestClass]
public sealed class ConnectionCheckQueueTests
{
    private static readonly (string Runs, string Checks)[] Fleets =
    [
        (PlatformWorkflows.ModuleExecutionQueue, PlatformWorkflows.ModuleCheckQueue),
        (PlatformWorkflows.HelmExecutionQueue, PlatformWorkflows.HelmCheckQueue)
    ];

    /// <summary>The activities that do a step's work, which only a fleet's check queue may serve.</summary>
    private static readonly string[] StepActivities =
    [
        ConnectionCheckActivityNames.ProbeTarget,
        ConnectionCheckActivityNames.VerifyIdentity,
        ConnectionCheckActivityNames.ProbeSourceAccess,
        ConnectionCheckActivityNames.ReadDirectory,
        ConnectionCheckActivityNames.FetchProposed,
        ConnectionCheckActivityNames.Fetch,
        ConnectionCheckActivityNames.RecordFetches
    ];

    /// <summary>The options the host's worker for <paramref name="queue"/> starts with.</summary>
    /// <remarks>Named as the host's own builder names them; the name's format is the hosting package's business.</remarks>
    private static TemporalWorkerServiceOptions Options(PlatformWorkerFactory factory, string queue) =>
        factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(queue, new ServiceCollection()).ConfigureOptions().Name);

    private static bool Serves(TemporalWorkerServiceOptions options, string activity) =>
        options.Activities.Any(definition => definition.Name == activity);

    // Why: a tool's queue is where its runs wait for a slot. A check routed there waited for whatever held it — at a
    // ceiling of one, a credential's "Checking…" sat behind an EKS cluster's apply.
    [TestMethod]
    public void EveryCheck_IsRoutedToACheckQueue_NeverToARunQueue()
    {
        var checkQueues = Fleets.Select(fleet => fleet.Checks).ToList();

        foreach (var target in Enum.GetValues<ExecutionTargetType>())
            CollectionAssert.Contains(checkQueues, ConnectionCheckRouting.QueueFor(target), target.ToString());

        foreach (var tool in Enum.GetValues<BlueprintToolType>())
            CollectionAssert.Contains(checkQueues, ConnectionCheckRouting.QueueFor(tool), tool.ToString());

        CollectionAssert.Contains(checkQueues, ConnectionCheckRouting.CredentialQueue);
    }

    // Why: the ceiling is what keeps tool work's cost bounded. A tool queue that lost the shared supplier would take
    // every step Temporal offered it, whatever MaxConcurrentSteps said.
    [TestMethod]
    public void AToolQueue_AdmitsItsActivitiesThroughTheToolSupplier()
    {
        using var factory = new PlatformWorkerFactory();
        var runs = factory.Services.GetRequiredService<ToolSlotSupplier>();

        foreach (var (runQueue, _) in Fleets)
            Assert.AreSame(runs, Options(factory, runQueue).Tuner?.ActivityTaskSlotSupplier, runQueue);
    }

    // Why: Temporal reserves a slot before it polls and names the activity only once a task has arrived, so the run
    // supplier cannot let a check through at the ceiling without letting a run through as well. A check queue it
    // governed would hold its poll for as long as the runs hold theirs.
    [TestMethod]
    public void ACheckQueue_HasSlotsOfItsOwn_OutsideTheRunAdmission()
    {
        using var factory = new PlatformWorkerFactory();

        foreach (var (_, checkQueue) in Fleets)
        {
            var options = Options(factory, checkQueue);

            Assert.IsNull(options.Tuner, checkQueue);
            Assert.AreEqual(CheckWorker.MaxConcurrentChecks, options.MaxConcurrentActivities, checkQueue);
        }
    }

    // Why: a check queue nothing serves holds every check of what its tool reaches for ever, and a run queue still
    // serving checks would answer the ones that landed there — behind its runs — and hide the misrouting.
    [TestMethod]
    public void ChecksAreServedOnTheCheckQueues_AndOnlyThere()
    {
        using var factory = new PlatformWorkerFactory();

        foreach (var (runQueue, checkQueue) in Fleets)
        {
            foreach (var activity in StepActivities)
            {
                Assert.IsTrue(Serves(Options(factory, checkQueue), activity), $"{checkQueue}: {activity}");
                Assert.IsFalse(Serves(Options(factory, runQueue), activity), $"{runQueue}: {activity}");
            }
        }
    }

    // Why: the Orchestrator starts an attempt by the workflow type's name, on the tool-neutral queue. A worker that
    // served the workflow under another name, or not there, would leave every check's steps pending, and its attempt
    // running, with no error anywhere.
    [TestMethod]
    public void TheExecutionQueue_RunsTheCheck_UnderTheNameTheOrchestratorStartsItBy()
    {
        using var factory = new PlatformWorkerFactory();
        var options = Options(factory, PlatformWorkflows.ExecutionQueue);

        Assert.IsTrue(options.Workflows.Any(workflow => workflow.Name == PlatformWorkflows.CheckConnection));

        foreach (var activity in new[]
                 {
                     ConnectionCheckActivityNames.Route,
                     WorkflowStepActivityNames.PassSteps,
                     WorkflowStepActivityNames.FailSteps,
                     WorkflowStepActivityNames.SettleSteps
                 })
        {
            Assert.IsTrue(Serves(options, activity), activity);
        }
    }
}
