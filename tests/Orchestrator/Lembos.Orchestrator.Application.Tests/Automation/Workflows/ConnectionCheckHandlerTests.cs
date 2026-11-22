using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A connection check is made in the Orchestrator from its subject's ask, one at a time per subject, and its answer is
/// both the subject's observation and the step's report (ADR018).
/// </summary>
[TestClass]
public class ConnectionCheckHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private ExecutionTarget AskedTarget()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var credential = TestData.TargetCredential(owner.Id, actor.Id);
        _database.Context.Credentials.Add(credential);

        var target = ExecutionTarget.Register(
            QualifiedName.Default("aws-prod"),
            new AwsAccountConnection("000000000001"),
            credential, [owner.Id],
            owner.Id, null, null, stateStore: null, actor.Id);

        target.RequestCheck(actor.Id);
        _database.Context.ExecutionTargets.Add(target);
        _database.Context.SaveChanges();
        return target;
    }

    private async Task<Guid?> StartAsync(ExecutionTarget target)
    {
        await using var writing = _database.NewContext();

        var made = await new StartConnectionCheckCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), WorkflowFixtures.CheckedSubjectResolver(writing),
                new TestPrincipal(null))
            .Handle(new StartConnectionCheckCommand(nameof(ConnectionCheckSubject.ExecutionTarget), target.Id), CancellationToken.None);

        await writing.SaveChangesAsync();
        return made;
    }

    private async Task AdvanceAsync(Guid workflowId)
    {
        await using var writing = _database.NewContext();

        await new AdvanceWorkflowCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), WorkflowFixtures.CheckedSubjectResolver(writing),
                new SourceInterfaceRepository(writing), new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing), new TestPrincipal(null))
            .Handle(new AdvanceWorkflowCommand(workflowId, 1), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<WorkflowStepRef> ProbeOfAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();
        var execution = await reading.GroupExecutions.SingleAsync(each => each.WorkflowId == workflowId);
        return new WorkflowStepRef(execution.Id, CheckConnectionWorkflow.StepKeys.Probe);
    }

    private async Task RecordAsync(ExecutionTarget target, string status, WorkflowStepRef step)
    {
        await using var writing = _database.NewContext();

        await new RecordExecutionTargetVerificationCommandHandler(
                new ExecutionTargetRepository(writing), new TestOwnershipGuard(), WorkflowFixtures.CheckStepResolver(writing),
                new TestPrincipal(null), TimeProvider.System)
            .Handle(new RecordExecutionTargetVerificationCommand(target.Id, status, "timed out", step), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    // Why: a check is made by a local trigger, acting as the platform, so every check a person asked for read "Asked by
    // the platform". The subject keeps who asked, and the check is made as theirs.
    [TestMethod]
    public async Task AnAskByAPerson_MakesTheCheckAsTheirs()
    {
        // Given
        var target = AskedTarget();
        Assert.IsNotNull(target.CheckRequestedById);

        // When
        await StartAsync(target);

        // Then
        await using var reading = _database.NewContext();
        var check = await reading.Workflows.SingleAsync();
        Assert.AreEqual(target.CheckRequestedById, check.CreatedById);
        Assert.AreEqual(target.CheckRequestedById, (await reading.GroupExecutions.SingleAsync()).CreatedById);
    }

    [TestMethod]
    public async Task AnAsk_MakesACheck_WithItsFirstAttemptAndAGroupExecutionPerGroup()
    {
        // Given
        var target = AskedTarget();

        // When
        var made = await StartAsync(target);

        // Then
        await using var reading = _database.NewContext();
        var check = Assert.IsInstanceOfType<CheckConnectionWorkflow>(await reading.Workflows.SingleAsync());
        Assert.AreEqual(check.Id, made);
        Assert.AreEqual(target.ToRef(), check.Subject);
        Assert.AreEqual(1, await reading.GroupExecutions.CountAsync(each => each.WorkflowId == check.Id && each.Attempt == 1));
    }

    // Why: two checks of one subject at once would race to write its answer, and the later-made one could be overtaken
    // by the earlier one's.
    [TestMethod]
    public async Task AnAskWhileACheckRuns_MakesNoSecondCheck()
    {
        // Given
        var target = AskedTarget();
        await StartAsync(target);

        // When
        var second = await StartAsync(target);

        // Then
        Assert.IsNull(second);
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, await reading.Workflows.CountAsync());
    }

    // Why: a check that heard "unreachable" has answered; its subject records it, its step reports it, and the asks it
    // was made for are settled.
    [TestMethod]
    public async Task AnAnswer_IsTheSubjectsAndTheSteps_AndTheAttemptEndsWithItsLastGroup()
    {
        // Given
        var target = AskedTarget();
        var checkId = (await StartAsync(target))!.Value;

        // When
        await RecordAsync(target, "Unreachable", await ProbeOfAsync(checkId));
        await AdvanceAsync(checkId);

        // Then
        await using var reading = _database.NewContext();
        var recorded = await reading.ExecutionTargets.SingleAsync(each => each.Id == target.Id);
        Assert.AreEqual(VerificationStatus.Unreachable, recorded.VerificationStatus);
        Assert.IsNull(recorded.CheckRequestedAt);

        var execution = await new GroupExecutionRepository(reading).ListForAttemptAsync(checkId, 1);
        var step = execution.Single().Steps.Single();
        Assert.AreEqual(StepStatus.Succeeded, step.Status);
        Assert.AreEqual(new ProbeTargetReport(VerificationStatus.Unreachable, "timed out"), step.Report);

        var check = (await new WorkflowRepository(reading).GetAsync(checkId))!;
        Assert.AreEqual(AttemptStatus.Succeeded, check.LatestAttempt!.Status);
    }

    // Why: a failed check's notification and webhook open the check that found it. The answer has to name that check,
    // or they would open the target's page and leave the reader to find which check failed.
    [TestMethod]
    public async Task AnAnswerThatChanged_NamesTheCheckThatFoundIt()
    {
        // Given
        var target = AskedTarget();
        var checkId = (await StartAsync(target))!.Value;
        var probe = await ProbeOfAsync(checkId);

        // When
        await RecordAsync(target, "Unreachable", probe);

        // Then
        await using var reading = _database.NewContext();
        var changed = await reading.AuditLog.SingleAsync(entry => entry.EventName == "execution-target-verification-changed");
        var recorded = System.Text.Json.JsonSerializer.Deserialize<ExecutionTargetVerificationChangedDomainEvent>(changed.Payload!, AuditLog.PayloadJson)!;
        Assert.AreEqual(probe.GroupExecutionId, recorded.CheckId);
    }

    // Why: the ask made while the first check ran is about a change it may not have seen; were it lost, the change would
    // never be checked.
    [TestMethod]
    public async Task AnAskMadeWhileACheckRan_MakesTheNextCheckOnceItEnds()
    {
        // Given
        var target = AskedTarget();
        var first = (await StartAsync(target))!.Value;

        await using (var asking = _database.NewContext())
        {
            (await asking.ExecutionTargets.SingleAsync(each => each.Id == target.Id)).RequestCheck(null);
            await asking.SaveChangesAsync();
        }

        await RecordAsync(target, "Reachable", await ProbeOfAsync(first));
        await AdvanceAsync(first);

        // When
        var next = await StartAsync(target);

        // Then
        Assert.IsNotNull(next);
        Assert.AreNotEqual(first, next);
    }

    // Why: a check that could not run has not answered its ask; left standing, the ask would read as an answer on its way
    // that nothing will bring, and were it to make a new check, a broken worker would be asked again and again. Retrying
    // it is a person's call.
    [TestMethod]
    public async Task AnAskTheFailedCheckWasMadeFor_IsClosedWithIt_AndNotCheckedTwice()
    {
        // Given
        var target = AskedTarget();
        var first = (await StartAsync(target))!.Value;

        await using (var failing = _database.NewContext())
        {
            var probe = await ProbeOfAsync(first);
            var execution = await new GroupExecutionRepository(failing).GetAsync(probe.GroupExecutionId);
            execution!.FailStep(probe.StepKey, "The worker could not reach the Orchestrator.", null);
            await failing.SaveChangesAsync();
        }

        await AdvanceAsync(first);

        // When
        var again = await StartAsync(target);

        // Then
        Assert.IsNull(again);
        await using var reading = _database.NewContext();
        var check = (await new WorkflowRepository(reading).GetAsync(first))!;
        Assert.AreEqual(AttemptStatus.Failed, check.LatestAttempt!.Status);
        Assert.Contains(CheckConnectionWorkflow.GroupKeys.Target, check.LatestAttempt.Reason!);
        Assert.IsNull((await reading.ExecutionTargets.SingleAsync(each => each.Id == target.Id)).CheckRequestedAt);
    }

    // ── A version's levels ──

    // Why: one check fetches every level of an environment blueprint's version, and its one answer is made from both.
    // Each level's own answer kept beside it is what lets the foundation's page say "found" while its slot level is
    // refused.
    [TestMethod]
    public async Task AVersionsCheck_RecordsWhatEachLevelsFetchFound_BesideTheVersionsAnswer()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var zone = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        static BlueprintArtifactSource Source(string path) =>
            new GitSource("https://github.com/acme/zones", "v2.0.0", path);

        var version = zone.DraftNewVersion(
            "2.0.0", Source("modules/zone"), null, null, actor.Id,
            composition: new BlueprintComposition(new TerraformTool(Source("modules/slot")), []));
        _database.Context.Blueprints.Add(zone);
        await _database.Context.SaveChangesAsync();

        var check = CheckConnectionWorkflow.For(version, createdById: null)!;
        var fetch = WorkflowFixtures.Save(
            _database.Context, check, CheckConnectionWorkflow.GroupKeys.Version, CheckConnectionWorkflow.StepKeys.Fetch);
        var fetchSlot = fetch with { StepKey = CheckConnectionWorkflow.StepKeys.FetchSlot };

        // When
        await using (var writing = _database.NewContext())
        {
            // The slot level's fetch first: which level a fetch is of is its step's to say, not its place in the list.
            await new RecordBlueprintVersionAvailabilityCommandHandler(
                    new BlueprintRepository(writing), new SourceInterfaceRepository(writing), WorkflowFixtures.CheckStepResolver(writing),
                    new TestPrincipal(null))
                .Handle(new RecordBlueprintVersionAvailabilityCommand(
                    zone.Id, version.Id, "Unauthorized", "Slot level: asked for credentials", ResolvedDigest: "sha256:own",
                    Fetched:
                    [
                        new FetchedArtifactDto(fetchSlot, "Unauthorized", "asked for credentials"),
                        new FetchedArtifactDto(fetch, "Available", Digest: "sha256:own")
                    ]), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var recorded = (await new BlueprintRepository(reading).GetVersionByIdAsync(version.Id))!;
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, recorded.AvailabilityStatus);
        Assert.AreEqual(BlueprintVersionAvailability.Available, recorded.OwnArtifactAvailability);
        Assert.IsNull(recorded.OwnArtifactMessage);
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, recorded.SlotArtifactAvailability);
        Assert.AreEqual("asked for credentials", recorded.SlotArtifactMessage);

        var steps = (await new GroupExecutionRepository(reading).GetAsync(fetch.GroupExecutionId))!;
        Assert.AreEqual(
            new FetchArtifactReport(BlueprintVersionAvailability.Unauthorized, "asked for credentials", null),
            steps.FindStep(CheckConnectionWorkflow.StepKeys.FetchSlot)!.Report);
    }
}
