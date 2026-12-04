using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A workflow's steps are fixed when it is created and its retries are attempts of it (ADR012); what a group did in
/// an attempt is a <see cref="GroupExecution"/> of its own, idempotent by state because its reports arrive at least
/// once.
/// </summary>
[TestClass]
public class WorkflowTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private static Credential Credential()
    {
        var identity = CredentialIdentity.For(CredentialType.AwsAccessKey, username: "AKIAIOSFODNN7EXAMPLE", roleArn: null,
            clientCertificate: null, url: null, serverUrl: null);

        return Domain.Aggregates.Infrastructure.Credentials.Credential.Register(QualifiedName.In("platform", "aws-keys"), identity,
            new ProtectedSecret("ciphertext", "test-purpose", DateTimeOffset.UtcNow), OwnerId, null, null);
    }

    private static ExecutionTarget Target() =>
        ExecutionTarget.Register(
            QualifiedName.In("platform", "aws-prod"),
            ExecutionTargetConnection.For(ExecutionTargetType.AwsAccount, "000000000000"),
            Credential(), [OwnerId],
            OwnerId, "seeded", capabilities: null, stateStore: null, createdById: null);

    private static BlueprintTool Module() =>
        BlueprintTool.For(
            new ToolChoice(BlueprintToolType.Terraform),
            new GitSource("https://github.com/acme/modules", "eks/v1.0.0", "eks"));

    private static (CheckConnectionWorkflow Check, GroupExecution Execution) Started()
    {
        var check = CheckConnectionWorkflow.For(Target(), createdById: null);
        var execution = new GroupExecution(check, check.LatestAttempt!, check.Groups.Single(), createdById: null);

        check.ClearDomainEvents();
        return (check, execution);
    }

    // ── Laid out when it is created ──

    [TestMethod]
    public void ACheckOfATarget_IsOneGroupThatProbesIt_WithItsFirstAttemptRunning()
    {
        // Given / When
        var check = CheckConnectionWorkflow.For(Target(), createdById: null);

        // Then
        var group = check.Groups.Single();
        Assert.AreEqual(CheckConnectionWorkflow.GroupKeys.Target, group.Key);
        Assert.AreEqual(WorkflowStepType.ProbeTarget, group.Steps.Single().Type);
        Assert.AreEqual(1, check.LatestAttempt!.Sequence);
        Assert.IsTrue(check.IsRunning);
        CollectionAssert.AreEqual(
            new[] { typeof(WorkflowCreatedDomainEvent), typeof(WorkflowAttemptStartedDomainEvent) },
            check.DomainEvents!.Select(e => e.GetType()).ToArray());
    }

    [TestMethod]
    public void AStepWithoutAKey_IsRefused()
    {
        // Given / When
        var lay = () => new Step(" ", WorkflowStepType.ProbeTarget, "Reach it");

        // Then
        Assert.Contains("needs a key", Assert.ThrowsExactly<OrchestratorDomainException>(lay).Message);
    }

    // Why: what the inspect will do is readable before it runs; an import nobody asked for is shown as not asked, not
    // left looking like a step that never got its turn.
    [TestMethod]
    public void AnInspect_IsItsToolsFourSteps_AndCarriesTheImportAsked()
    {
        // Given
        var asked = SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), EnvironmentLevel.Slot, null);
        var source = new GitSource("https://github.com/acme/charts", "v1", "web");
        asked.RequestImport(source, inputs: true, outputs: false, null);
        var unasked = SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), level: null, null);

        // When
        var chart = InspectWorkflow.For(asked, BlueprintTool.For(new ToolChoice(BlueprintToolType.Helm), source), createdById: null);
        var module = InspectWorkflow.For(unasked, BlueprintTool.For(new ToolChoice(BlueprintToolType.Terraform), source), createdById: null);

        // Then
        Assert.IsInstanceOfType<InspectChartWorkflow>(chart);
        Assert.IsInstanceOfType<InspectModuleWorkflow>(module);
        CollectionAssert.AreEqual(
            new[] { WorkflowStepType.FetchArtifact, WorkflowStepType.ReadInterface, WorkflowStepType.RecordInterface, WorkflowStepType.ImportInterface },
            chart.Groups.Single().Steps.Select(step => step.Type).ToArray());
        Assert.AreEqual(new InspectImport(true, false, source.ToString(), null), chart.Import);
        Assert.AreEqual(EnvironmentLevel.Slot, chart.Level);
        Assert.IsNull(chart.ImportInactive);
        Assert.AreEqual("No import was asked for.", module.ImportInactive);
        Assert.AreEqual(asked.ToRef(), chart.Subject);
    }

    // Why: a fetch is one act whatever the source, but what a person reads should say what it gets — a repository
    // cloned at its reference, an image pulled at its tag — rather than "Fetch the module" for every one.
    [TestMethod]
    public void AFetchStep_IsLabelledWithWhatItGets_AndTheActItsSourceNames()
    {
        // Given
        var reading = SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), level: null, null);
        var chart = new OciSource("ghcr.io", "lembos/charts/web-service", "1.4.2");

        // When
        var cloned = InspectWorkflow.For(reading, Module(), createdById: null);
        var pulled = InspectWorkflow.For(reading, BlueprintTool.For(new ToolChoice(BlueprintToolType.Helm), chart), createdById: null);

        // Then
        Assert.AreEqual("Clone github.com/acme/modules//eks at eks/v1.0.0", cloned.Groups.Single().Steps.First().Label);
        Assert.AreEqual("Pull ghcr.io/lembos/charts/web-service:1.4.2", pulled.Groups.Single().Steps.First().Label);
        Assert.AreEqual(InspectWorkflow.StepKeys.Fetch, pulled.Groups.Single().Steps.First().Key);
    }

    // ── Attempts ──

    [TestMethod]
    public void Retry_WhileAnAttemptRuns_IsRefused()
    {
        // Given
        var (check, _) = Started();

        // When
        var retry = () => check.Retry(retriedById: null);

        // Then
        Assert.Contains("still running", Assert.ThrowsExactly<OrchestratorDomainException>(retry).Message);
    }

    [TestMethod]
    public void Retry_AfterAFailedAttempt_OpensTheNextOverTheSameSteps()
    {
        // Given
        var (check, _) = Started();
        check.EndAttempt(1, AttemptStatus.Failed, "The worker could not reach the Orchestrator.", endedById: null);

        // When
        var next = check.Retry(retriedById: null);

        // Then
        Assert.AreEqual(2, next.Sequence);
        Assert.AreSame(next, check.LatestAttempt);
        Assert.IsTrue(check.IsRunning);
        Assert.AreEqual(1, check.Groups.Count);
    }

    [TestMethod]
    public void Retry_AfterASucceededAttempt_IsRefused()
    {
        // Given
        var (check, _) = Started();
        check.EndAttempt(1, AttemptStatus.Succeeded, reason: null, endedById: null);

        // When
        var retry = () => check.Retry(retriedById: null);

        // Then
        Assert.Contains("nothing to retry", Assert.ThrowsExactly<OrchestratorDomainException>(retry).Message);
    }

    // Why: the attempt's end is decided by a trigger that runs at least once; a second ending must not rewrite the
    // first, nor announce it twice.
    [TestMethod]
    public void EndAttempt_Twice_KeepsTheFirstEnding_AndRaisesOneEvent()
    {
        // Given
        var (check, _) = Started();

        // When
        check.EndAttempt(1, AttemptStatus.Succeeded, reason: null, endedById: null);
        check.EndAttempt(1, AttemptStatus.Failed, "late", endedById: null);

        // Then
        Assert.AreEqual(AttemptStatus.Succeeded, check.LatestAttempt!.Status);
        Assert.AreEqual(1, check.DomainEvents!.OfType<WorkflowAttemptEndedDomainEvent>().Count());
    }

    // ── A group's execution ──

    [TestMethod]
    public void AStepCompleted_EndsItsGroup_WithTheReportAndOneEndedEvent()
    {
        // Given
        var (_, execution) = Started();
        execution.StartStep("probe", byId: null);

        // When
        execution.CompleteStep("probe", new ProbeTargetReport(VerificationStatus.Reachable, null), byId: null);

        // Then
        var step = execution.Steps.Single();
        Assert.AreEqual(StepStatus.Succeeded, step.Status);
        Assert.AreEqual(new ProbeTargetReport(VerificationStatus.Reachable, null), step.Report);
        Assert.IsTrue(execution.IsEnded);
        Assert.AreEqual(StepStatus.Succeeded, execution.Status);
        Assert.AreEqual(1, execution.DomainEvents!.OfType<GroupExecutionEndedDomainEvent>().Count());
    }

    // Why: a check that heard "unreachable" has answered; only a step that could not ask fails the check.
    [TestMethod]
    public void ANegativeAnswer_IsAStepThatSucceeded()
    {
        // Given
        var (_, execution) = Started();

        // When
        execution.CompleteStep("probe", new ProbeTargetReport(VerificationStatus.Unreachable, "timed out"), byId: null);

        // Then
        Assert.AreEqual(StepStatus.Succeeded, execution.Status);
    }

    [TestMethod]
    public void AReportOfAnotherStepType_IsRefused()
    {
        // Given
        var (_, execution) = Started();

        // When
        var complete = () => execution.CompleteStep(
            "probe", new ReadDirectoryReport(VerificationStatus.Reachable, null), byId: null);

        // Then
        Assert.Contains("reports as one", Assert.ThrowsExactly<OrchestratorDomainException>(complete).Message);
    }

    // Why: a redelivered report is the activity's retry, not a second answer; it must change nothing and say nothing.
    [TestMethod]
    public void TheSameReportTwice_ChangesNothing_AndRaisesNothing()
    {
        // Given
        var (_, execution) = Started();
        var report = new ProbeTargetReport(VerificationStatus.Reachable, null);
        execution.CompleteStep("probe", report, byId: null);
        execution.ClearDomainEvents();
        var token = execution.ConcurrencyToken;

        // When
        execution.CompleteStep("probe", report, byId: null);

        // Then
        Assert.IsTrue(execution.DomainEvents is null or { Count: 0 });
        Assert.AreEqual(token, execution.ConcurrencyToken);
    }

    [TestMethod]
    public void AStepMarkedInactive_KeepsItsReason_AndIsNotAFailure()
    {
        // Given
        var (_, execution) = Started();

        // When
        execution.MarkStepInactive("probe", "The target was decommissioned before it was reached.", byId: null);

        // Then
        var step = execution.Steps.Single();
        Assert.AreEqual(StepStatus.Inactive, step.Status);
        Assert.AreEqual("The target was decommissioned before it was reached.", step.Reason);
        Assert.AreEqual(StepStatus.Inactive, execution.Status);
    }

    [TestMethod]
    public void AFailedStep_FailsItsGroup()
    {
        // Given
        var (_, execution) = Started();
        execution.StartStep("probe", byId: null);

        // When
        execution.FailStep("probe", "The Orchestrator could not be reached.", byId: null);

        // Then
        Assert.AreEqual(StepStatus.Failed, execution.Status);
        Assert.IsTrue(execution.IsEnded);
    }

    [TestMethod]
    public void AnInterruptedStep_IsPendingAgain_AndCounted()
    {
        // Given
        var (_, execution) = Started();
        execution.StartStep("probe", byId: null);

        // When
        execution.InterruptStep("probe", retryAt: null, byId: null);

        // Then
        Assert.AreEqual(StepStatus.Pending, execution.Steps.Single().Status);
        Assert.AreEqual(1, execution.Interruptions);
        Assert.AreEqual(StepExecution.InterruptedReason, execution.FindStep("probe")!.Reason, "It says why it waits, and what happens next.");
        Assert.IsFalse(execution.IsEnded);
    }

    // Why: a step that waits to be tried again shows when the next try is due, and a reader counts down to it. A time
    // kept after the next try started would count down to a try that already came.
    [TestMethod]
    public void AnInterruptedStep_KeepsWhenItIsTriedAgain_UntilItStartsAgain()
    {
        // Given
        var (_, execution) = Started();
        execution.StartStep("probe", byId: null);
        var due = DateTimeOffset.UtcNow.AddMinutes(6);

        // When
        execution.InterruptStep("probe", due, byId: null);
        var waiting = execution.FindStep("probe")!.RetryAt;
        execution.StartStep("probe", byId: null);

        // Then
        Assert.AreEqual(due, waiting);
        Assert.IsNull(execution.FindStep("probe")!.RetryAt);
    }

    // Why: a reading arrives in batches; a page shows how far it got while the step runs, and a batch sent again must
    // move nothing and say nothing.
    [TestMethod]
    public void ProgressOfAStep_KeepsItRunning_AndTheSameProgressRaisesNothing()
    {
        // Given
        var subject = SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), level: null, null);
        var inspect = InspectWorkflow.For(subject, Module(), createdById: null);
        var execution = new GroupExecution(inspect, inspect.LatestAttempt!, inspect.Groups.Single(), createdById: null);
        execution.CompleteStep(InspectWorkflow.StepKeys.Fetch,
            new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:a"), byId: null);
        execution.CompleteStep(InspectWorkflow.StepKeys.Read, new ReadInterfaceReport(SourceInterfaceState.Read, null, 3), byId: null);
        execution.ReportStepProgress(InspectWorkflow.StepKeys.Record, new RecordInterfaceReport(1, 3), byId: null);
        execution.ClearDomainEvents();

        // When
        execution.ReportStepProgress(InspectWorkflow.StepKeys.Record, new RecordInterfaceReport(1, 3), byId: null);

        // Then
        var step = execution.FindStep(InspectWorkflow.StepKeys.Record)!;
        Assert.AreEqual(StepStatus.Running, step.Status);
        Assert.AreEqual(new RecordInterfaceReport(1, 3), step.Report);
        Assert.IsTrue(execution.DomainEvents is null or { Count: 0 });
    }

    [TestMethod]
    public void AnEndedStep_CannotBeStartedAgain()
    {
        // Given
        var (_, execution) = Started();
        execution.CompleteStep("probe", new ProbeTargetReport(VerificationStatus.Reachable, null), byId: null);

        // When
        var start = () => execution.StartStep("probe", byId: null);

        // Then
        Assert.Contains("already ended", Assert.ThrowsExactly<OrchestratorDomainException>(start).Message);
    }

    // ── The graph ──

    /// <summary>A workflow laid out as a test needs it: groups that follow one another, as a release's will.</summary>
    private sealed class Graph(IReadOnlyList<StepGroup> groups)
        : Workflow(WorkflowType.CheckConnection, EntityRef.To("execution-target", Guid.CreateVersion7()), groups, createdById: null);

    private static Step Probe(string key) => new(key, WorkflowStepType.ProbeTarget, $"Probe {key}");

    private static (Graph Workflow, IReadOnlyList<GroupExecution> Executions) Chain()
    {
        var workflow = new Graph(
        [
            new CheckStepGroup("a", "A", [Probe("probe")]),
            new CheckStepGroup("b", "B", [Probe("probe")], dependsOn: ["a"]),
            new CheckStepGroup("c", "C", [Probe("probe")], dependsOn: ["b"])
        ]);

        return (workflow, [.. workflow.Groups.Select(group => new GroupExecution(workflow, workflow.LatestAttempt!, group, createdById: null))]);
    }

    [TestMethod]
    public void AStepFollowingOneNotListedBeforeIt_IsRefused()
    {
        // Given / When
        var lay = () => new Graph([new CheckStepGroup("a", "A", [Probe("first"), new Step("second", WorkflowStepType.ProbeTarget, "Second", ["third"])])]);

        // Then
        Assert.Contains("not listed before it", Assert.ThrowsExactly<OrchestratorDomainException>(lay).Message);
    }

    [TestMethod]
    public void AGroupFollowingOneNotLaidOutBeforeIt_IsRefused()
    {
        // Given / When
        var lay = () => new Graph([new CheckStepGroup("a", "A", [Probe("probe")], dependsOn: ["b"]), new CheckStepGroup("b", "B", [Probe("probe")])]);

        // Then
        Assert.Contains("not laid out before it", Assert.ThrowsExactly<OrchestratorDomainException>(lay).Message);
    }

    // Why: the graph is what makes a step's work safe to start; a step done before what it follows would act on nothing
    // read, or record a reading never made.
    [TestMethod]
    public void AStepsWork_WaitsForTheStepsItFollows()
    {
        // Given
        var subject = SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), level: null, null);
        var inspect = InspectWorkflow.For(subject, Module(), createdById: null);
        var execution = new GroupExecution(inspect, inspect.LatestAttempt!, inspect.Groups.Single(), createdById: null);

        // When
        var early = () => execution.CompleteStep(
            InspectWorkflow.StepKeys.Read, new ReadInterfaceReport(SourceInterfaceState.Read, null), byId: null);
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(early);
        execution.CompleteStep(InspectWorkflow.StepKeys.Fetch,
            new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:a"), byId: null);
        early();

        // Then
        Assert.Contains("follows 'fetch'", refused.Message);
        Assert.AreEqual(StepStatus.Succeeded, execution.FindStep(InspectWorkflow.StepKeys.Read)!.Status);
    }

    // Why: a group run before the groups it follows passed would deploy past a stage that failed; one left pending once
    // they cannot pass would hold its attempt open for ever.
    [TestMethod]
    public void AGroup_IsReachedOnceTheGroupsBeforeItPass_AndCancelledWithWhyOnceOneCannot()
    {
        // Given
        var (workflow, executions) = Chain();
        var (a, b, c) = (executions[0], executions[1], executions[2]);
        var unreached = () => b.StartStep("probe", byId: null);

        // When
        var early = Assert.ThrowsExactly<OrchestratorDomainException>(unreached);
        a.CompleteStep("probe", new ProbeTargetReport(VerificationStatus.Reachable, null), byId: null);
        WorkflowGraph.Advance(workflow, executions, byId: null);
        var reached = (b.IsReached, c.IsReached);

        b.FailStep("probe", "The Orchestrator could not be reached.", byId: null);
        WorkflowGraph.Advance(workflow, executions, byId: null);

        // Then
        Assert.Contains("has not been reached", early.Message);
        Assert.AreEqual((true, false), reached);
        Assert.AreEqual(StepStatus.Cancelled, c.Status);
        Assert.AreEqual("Not reached: B did not pass.", c.FindStep("probe")!.Reason);
        Assert.IsTrue(executions.All(execution => execution.IsEnded));
    }

    // Why: a step held on an approval or a queue is reached, not stuck; a reader needs what it waits on, and a reminder
    // that changes nothing must announce nothing.
    [TestMethod]
    public void AWaitingStep_SaysWhatItWaitsOn_AndRunsOnceLetGo()
    {
        // Given
        var (_, execution) = Started();
        execution.WaitStep("probe", "Owed approval by Platform Leads", byId: null);
        execution.ClearDomainEvents();

        // When
        execution.WaitStep("probe", "Owed approval by Platform Leads", byId: null);
        var held = (execution.Status, execution.FindStep("probe")!.Reason, Quiet: execution.DomainEvents is null or { Count: 0 });
        execution.StartStep("probe", byId: null);

        // Then
        Assert.AreEqual((StepStatus.Waiting, "Owed approval by Platform Leads", true), held);
        Assert.AreEqual(StepStatus.Running, execution.FindStep("probe")!.Status);
        Assert.IsNull(execution.FindStep("probe")!.Reason);
    }

    // ── What an answer settles ──

    // Why: an ask made while a check runs is about a change that check may not have seen; were its answer to clear it,
    // the change would never be checked.
    [TestMethod]
    public void AnAskMadeWhileTheCheckRan_OutlivesItsAnswer()
    {
        // Given
        var target = Target();
        var checkMadeAt = DateTimeOffset.UtcNow;
        target.RequestCheck(modifiedByUserId: null);

        // When
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow, askedUpTo: checkMadeAt.AddSeconds(-1));

        // Then
        Assert.IsNotNull(target.CheckRequestedAt);
    }

    [TestMethod]
    public void AnAnswerToTheCheckAskedFor_SettlesTheAsk()
    {
        // Given
        var target = Target();
        target.RequestCheck(modifiedByUserId: null);

        // When
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow, askedUpTo: DateTimeOffset.UtcNow);

        // Then
        Assert.IsNull(target.CheckRequestedAt);
    }

    // Why: an ask stands only while an answer is on its way; one an ended check could not answer would otherwise read as
    // "checking" for good.
    [TestMethod]
    public void TheEndOfACheck_ClosesEveryAskOfACredentialItWasMadeFor()
    {
        // Given
        var credential = Credential();
        credential.RequestCheck(modifiedByUserId: null);

        // When
        credential.CloseCheckRequests(upTo: DateTimeOffset.UtcNow);

        // Then
        Assert.IsNull(CheckConnectionWorkflow.RequestedAt(credential));
    }

    [TestMethod]
    public void TheEndOfACheck_LeavesAnAskMadeSince()
    {
        // Given
        var target = Target();
        var checkMadeAt = DateTimeOffset.UtcNow;
        target.RequestCheck(modifiedByUserId: null);

        // When
        target.CloseCheckRequests(upTo: checkMadeAt.AddSeconds(-1));

        // Then
        Assert.IsNotNull(target.CheckRequestedAt);
    }

    [TestMethod]
    public void AnAsk_WaitsUntilACheckIsMadeAfterIt()
    {
        // Given
        var check = CheckConnectionWorkflow.For(Target(), createdById: null);

        // When / Then
        Assert.IsTrue(Workflow.Waits(DateTimeOffset.UtcNow, latest: null));
        Assert.IsFalse(Workflow.Waits(check.CreatedAt.AddSeconds(-1), check));
        Assert.IsTrue(Workflow.Waits(check.CreatedAt.AddSeconds(1), check));
        Assert.IsFalse(Workflow.Waits(requestedAt: null, check));
    }
}
