using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows;
using Temporalio.Testing;

namespace Lembos.Platform.Worker.Tests.Workflows;

/// <summary>
/// The last sweep every workflow's steps go through — a check's, an inspect's, an instance step group's: what was never
/// reached ends inactive, what was left running ends failed, and what already ended is left alone.
/// </summary>
/// <remarks>
/// An attempt ends only once every step has, so a step the sweep misses holds its attempt open — and, for an instance
/// step group, nothing more is asked of its instance until it ends.
/// </remarks>
[TestClass]
public sealed class WorkflowStepEndingsTests
{
    private const string NotReached = "Not reached: a step before it did not pass.";
    private const string LeftRunning = "Its work stopped without ending it.";

    private static readonly Guid WorkflowId = Guid.CreateVersion7();
    private static readonly Guid GroupExecutionId = Guid.CreateVersion7();

    private static WorkflowStep Step(string key) => new(WorkflowId, 1, GroupExecutionId, "slot-eu-west-1a", key);

    /// <summary>The Orchestrator holding one group whose steps stand as given.</summary>
    private static OrchestratorStandIn Holding(params (string Key, StepStatus Status)[] steps) =>
        new OrchestratorStandIn().Answer(nameof(IOrchestratorInternalClient.GetWorkflowAttempt), () =>
            new GetWorkflowAttemptResult(new GetWorkflowAttempt_WorkflowAttempt_ProvisionWorkflow(
                WorkflowId,
                "environment",
                Guid.CreateVersion7(),
                [new GetWorkflowAttempt_WorkflowAttempt_Attempts_Attempt(1, AttemptStatus.Running)],
                [
                    new GetWorkflowAttempt_WorkflowAttempt_Executions_GroupExecution(
                        GroupExecutionId,
                        "slot-eu-west-1a",
                        [
                            .. steps.Select(step => new GetWorkflowAttempt_WorkflowAttempt_Executions_Steps_StepExecution(
                                step.Key, step.Status, reason: null, report: null))
                        ])
                ])));

    private static Task SettleAsync(OrchestratorStandIn orchestrator, params string[] keys) =>
        new ActivityEnvironment().RunAsync(() =>
            new WorkflowStepEndings(orchestrator.Client).SettleAsync([.. keys.Select(Step)], NotReached, LeftRunning));

    // Why: a step after one that failed is never reached by the work. Left pending, it held its attempt open for ever.
    [TestMethod]
    public async Task APendingStep_EndsInactive_SayingItWasNotReached()
    {
        var orchestrator = Holding(("plan", StepStatus.Pending));

        await SettleAsync(orchestrator, "plan");

        var passed = orchestrator.Sent<MarkWorkflowStepInactiveInput>(nameof(IOrchestratorInternalClient.MarkWorkflowStepInactive));

        Assert.HasCount(1, passed);
        Assert.AreEqual("plan", passed[0].StepKey);
        Assert.AreEqual(NotReached, passed[0].Reason);
        Assert.IsEmpty(orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep)));
    }

    // Why: a step whose ending was lost — a recording that never got through, a worker gone for good — reads as work
    // still going. Ending it inactive would claim nothing needed doing; it did, and stopped.
    [TestMethod]
    public async Task ARunningOrHeldStep_EndsFailed_SayingItsWorkStopped()
    {
        var orchestrator = Holding(("init", StepStatus.Running), ("policy", StepStatus.Waiting));

        await SettleAsync(orchestrator, "init", "policy");

        var failed = orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep));

        Assert.AreSequenceEqual(["init", "policy"], [.. failed.Select(input => input.StepKey)]);
        Assert.IsTrue(failed.All(input => input.Error == LeftRunning));
        Assert.IsEmpty(orchestrator.Sent<MarkWorkflowStepInactiveInput>(nameof(IOrchestratorInternalClient.MarkWorkflowStepInactive)));
    }

    // Why: the sweep runs at least once (ADR007), and after the work recorded what it did. A step it moved again would
    // be refused as already ended — and a refusal spends the sweep's retries and leaves the steps after it open.
    [TestMethod]
    public async Task AStepThatEnded_IsLeftAlone()
    {
        var orchestrator = Holding(
            ("resolve", StepStatus.Succeeded),
            ("init", StepStatus.Failed),
            ("plan", StepStatus.Inactive),
            ("policy", StepStatus.Skipped));

        await SettleAsync(orchestrator, "resolve", "init", "plan", "policy");

        Assert.AreSequenceEqual([nameof(IOrchestratorInternalClient.GetWorkflowAttempt)], orchestrator.Operations);
    }

    // Why: a step the sweep cannot find — its attempt or its group gone — has nothing to be ended on.
    [TestMethod]
    public async Task AStepNoLongerThere_IsLeftAlone()
    {
        var orchestrator = Holding(("resolve", StepStatus.Succeeded));

        await SettleAsync(orchestrator, "resolve", "plan");

        Assert.AreSequenceEqual([nameof(IOrchestratorInternalClient.GetWorkflowAttempt)], orchestrator.Operations);
    }

    // Why: an instance step group's steps follow each other. The first one its tool work left open is where the work
    // stopped; the ones after it were never reached, and failing them with the same reason would send a reader to the
    // wrong step.
    [TestMethod]
    public async Task FailingTheFirstStepLeftOpen_LeavesTheStepsAfterItForTheSweep()
    {
        var orchestrator = Holding(("apply", StepStatus.Skipped), ("outputs", StepStatus.Pending), ("after", StepStatus.Pending));

        await new ActivityEnvironment().RunAsync(() =>
            new WorkflowStepEndings(orchestrator.Client).FailFirstAsync(
                [Step("apply"), Step("outputs"), Step("after")], "The worker gave up."));

        var failed = orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep));

        Assert.AreSequenceEqual(["outputs"], [.. failed.Select(input => input.StepKey)]);
        Assert.AreEqual("The worker gave up.", failed[0].Error);
    }

    // Why: a tool that failed a step already said why there, with what it printed. The activity's failure is that same
    // failure, and recording it again on the next step would say the next step failed.
    [TestMethod]
    public async Task AStepTheToolFailed_IsTheOnlyFailureRecorded()
    {
        var orchestrator = Holding(("apply", StepStatus.Failed), ("outputs", StepStatus.Pending));

        await new ActivityEnvironment().RunAsync(() =>
            new WorkflowStepEndings(orchestrator.Client).FailFirstAsync([Step("apply"), Step("outputs")], "terraform apply failed."));

        Assert.IsEmpty(orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep)));
    }

    // Why: a step its work failed already says why, with what it printed; failing it again with the activity's
    // reason would be refused, and would have replaced the better reason had it not been.
    [TestMethod]
    public async Task FailingTheStepsLeftOpen_LeavesTheOneTheToolFailedAlone()
    {
        var orchestrator = Holding(("init", StepStatus.Failed), ("plan", StepStatus.Pending));

        await new ActivityEnvironment().RunAsync(() =>
            new WorkflowStepEndings(orchestrator.Client).FailAsync([Step("init"), Step("plan")], "The worker gave up."));

        var failed = orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep));

        Assert.AreSequenceEqual(["plan"], [.. failed.Select(input => input.StepKey)]);
    }
}
