using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// The Worker's sweeps over group executions: a group whose workflow stopped reporting is settled (ADR012), and a
/// step's transcript past retention is removed with its beginning and end kept on the step (ADR013).
/// </summary>
[TestClass]
public class GroupExecutionSweepTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;
    private TranscriptStore _store = null!;

    private static readonly TranscriptRetention OneDay = new(TimeSpan.FromDays(1));

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _transcripts = new TranscriptFolder();
        _store = _transcripts.Store();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _transcripts.Dispose();
    }

    // ── Liveness ──

    // Why: quiet is measured from the last write to the group, and the threshold is the sweep's to set. A group written
    // a moment ago is not quiet yet; the same group is, once the threshold has passed.
    [TestMethod]
    public async Task AGroupWithAStepRunning_IsQuiet_OnceNothingHasWrittenToItForTheThreshold()
    {
        // Given
        var init = await RunningAsync();

        // When
        var notYet = await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(-10));
        var quiet = await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsEmpty(notYet);
        Assert.HasCount(1, quiet);
        Assert.AreEqual(init.GroupExecutionId, quiet[0].Id);
        Assert.AreEqual(StepGroupType.Provision, quiet[0].GroupType);
        Assert.IsFalse(quiet[0].IsStopping);
        Assert.AreEqual(await TokenAsync(init.GroupExecutionId), quiet[0].ConcurrencyToken);
    }

    // Why: a group with no step running owes no workflow yet — the trigger table starts it — and one that ended owes
    // none. Listing either would have the sweep fail work nothing was meant to be running.
    [TestMethod]
    public async Task AGroupWithNoStepRunning_IsNotListed()
    {
        // Given
        await ResourceApplies.AppliedAsync(_database);

        // When
        var quiet = await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsEmpty(quiet);
    }

    // Why: this is the case the sweep exists for. A step says it runs, nothing runs it, and the group would hold its
    // instance for ever. The running step fails saying why, keeping what it printed; the steps after it were never
    // reached; and the group ends, so Retry can take it up.
    [TestMethod]
    public async Task AGroupNothingRuns_IsSettled_ItsRunningStepFailed_AndTheRestNotReached()
    {
        // Given
        var init = await RunningAsync();
        await AppendAsync(init, "Initializing the backend...\n");
        var listed = (await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1))).Single();

        // When
        await SettleAsync(listed.Id, listed.ConcurrencyToken);
        await SettleAsync(listed.Id, listed.ConcurrencyToken);

        // Then
        var execution = await ExecutionAsync(init.GroupExecutionId);
        Assert.IsTrue(execution.IsEnded);
        Assert.AreEqual(StepStatus.Failed, execution.Status);

        var failed = execution.FindStep(InstanceWorkflow.Keys.Init)!;
        Assert.AreEqual(StepStatus.Failed, failed.Status);
        Assert.AreEqual(SettleQuietGroupExecutionCommandHandler.WorkflowEnded, failed.Error);
        Assert.IsNotNull(failed.Transcript, "What it printed before its workflow went was not kept.");

        var notReached = execution.FindStep(InstanceWorkflow.Keys.Plan)!;
        Assert.AreEqual(StepStatus.Inactive, notReached.Status);
        Assert.AreEqual(SettleQuietGroupExecutionCommandHandler.NotReached, notReached.Reason);

        Assert.IsEmpty(await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    // Why: a write after the sweep listed the group means something runs it after all — a worker that came back.
    // Failing it then would end work that is going on.
    [TestMethod]
    public async Task AGroupWrittenSinceItWasListed_IsRefused_AndLeftAsItIs()
    {
        // Given
        var init = await RunningAsync();
        var listed = (await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1))).Single();
        await AppendAsync(init, "Still here.\n");
        await SendAsync(context => Steps(context).CompleteAsync(init));

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SettleAsync(listed.Id, listed.ConcurrencyToken));

        // Then
        Assert.Contains("written since", refused.Message);
        var execution = await ExecutionAsync(init.GroupExecutionId);
        Assert.IsFalse(execution.IsEnded);
        Assert.AreEqual(StepStatus.Succeeded, execution.FindStep(InstanceWorkflow.Keys.Init)!.Status);
    }

    // Why: somebody asked for the stop. Nothing running the group any more is the stop having happened, however it did;
    // failing it would say something broke when what happened was what was asked for.
    [TestMethod]
    public async Task AGroupAskedToStop_IsSettledCancelled()
    {
        // Given
        var (scenario, init) = await RunningInAsync();
        await SendAsync(async context =>
        {
            var execution = (await new GroupExecutionRepository(context).GetAsync(init.GroupExecutionId))!;
            execution.RequestCancel("Not needed any more.", scenario.ActorId);
        });
        var listed = (await QuietAsync(DateTimeOffset.UtcNow.AddMinutes(1))).Single();

        // When
        await SettleAsync(listed.Id, listed.ConcurrencyToken);

        // Then
        Assert.IsTrue(listed.IsStopping);
        var settled = await ExecutionAsync(init.GroupExecutionId);
        Assert.AreEqual(StepStatus.Cancelled, settled.Status);
        Assert.AreEqual("Cancelled: Not needed any more.", settled.FindStep(InstanceWorkflow.Keys.Init)!.Reason);
    }

    // ── Transcript retention ──

    // Why: retention promises to remove what is past its age, and only that. What goes is said on the step, with its
    // first and last lines kept, so a reader still sees how it began and ended; asking again changes nothing.
    [TestMethod]
    public async Task AStepsTranscriptPastRetention_IsRemoved_KeepingItsBeginningAndEnd()
    {
        // Given
        var init = await RunningAsync();
        await AppendAsync(init, "Terraform has been successfully initialized!\n");
        await SendAsync(context => Steps(context).CompleteAsync(init));

        var now = new At(DateTimeOffset.UtcNow);
        var later = new At(DateTimeOffset.UtcNow.AddDays(2));

        // Then — not due yet, and refused if asked anyway.
        Assert.IsEmpty(await DueAsync(now));
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RemoveAsync(init, now));

        // When — two days on.
        Assert.AreEqual(new StepExecutionKeyDto(init.GroupExecutionId, init.StepKey), (await DueAsync(later)).Single());
        await RemoveAsync(init, later);
        await RemoveAsync(init, later);

        // Then
        var step = (await ExecutionAsync(init.GroupExecutionId)).FindStep(init.StepKey)!;
        Assert.IsNotNull(step.TranscriptRemovedAt);
        Assert.AreEqual("Kept for 1 day", step.TranscriptRemovalPolicy);
        Assert.AreEqual("Terraform has been successfully initialized!\n", step.TranscriptHead);
        Assert.IsNotNull(step.Transcript, "What went is still said: its size and line count stay.");

        Assert.IsFalse(
            Directory.Exists(_transcripts.Root)
            && Directory.EnumerateFiles(_transcripts.Root, "*", SearchOption.AllDirectories).Any(),
            "The transcript's files outlived its removal.");

        Assert.IsEmpty(await DueAsync(later));
    }

    // ── Helpers ──

    /// <summary>An apply whose configuration was worked out and whose workspace step the worker started.</summary>
    private async Task<WorkflowStepRef> RunningAsync() => (await RunningInAsync()).Init;

    private async Task<(DeliveryScenario Scenario, WorkflowStepRef Init)> RunningInAsync()
    {
        var (scenario, resolve) = await ResourceApplies.AppliedAsync(_database);
        await ResourceApplies.ResolveAsync(_database, resolve);
        var init = resolve with { StepKey = InstanceWorkflow.Keys.Init };

        await SendAsync(context => new StartWorkflowStepCommandHandler(Moves(context))
            .Handle(new StartWorkflowStepCommand(init.GroupExecutionId, init.StepKey), CancellationToken.None).AsTask());

        return (scenario, init);
    }

    private async Task AppendAsync(WorkflowStepRef step, string text)
    {
        var stepId = (await ExecutionAsync(step.GroupExecutionId)).FindStep(step.StepKey)!.Id;

        await SendAsync(context => new AppendExecutionLogCommandHandler(
                new DiscardedExecutionLogChannel(), new GroupExecutionRepository(context), _store)
            .Handle(new AppendExecutionLogCommand(step.GroupExecutionId, stepId, 1, text), CancellationToken.None)
            .AsTask());
    }

    private async Task<IReadOnlyList<QuietGroupExecutionDto>> QuietAsync(DateTimeOffset quietSince)
    {
        await using var reading = _database.NewContext();

        return await new ListQuietGroupExecutionsQueryHandler(new GroupExecutionReadStore(reading))
            .Handle(new ListQuietGroupExecutionsQuery(quietSince), CancellationToken.None);
    }

    private Task SettleAsync(Guid id, long expectedConcurrencyToken) =>
        SendAsync(context => new SettleQuietGroupExecutionCommandHandler(
                new GroupExecutionRepository(context), new StepTranscriptRecorder(_store), new TestPrincipal(null))
            .Handle(new SettleQuietGroupExecutionCommand(id, expectedConcurrencyToken), CancellationToken.None).AsTask());

    private async Task<IReadOnlyList<StepExecutionKeyDto>> DueAsync(TimeProvider clock)
    {
        await using var reading = _database.NewContext();

        return await new ListStepTranscriptsPastRetentionQueryHandler(new GroupExecutionReadStore(reading), OneDay, clock)
            .Handle(new ListStepTranscriptsPastRetentionQuery(), CancellationToken.None);
    }

    private Task RemoveAsync(WorkflowStepRef step, TimeProvider clock) =>
        SendAsync(context => new RemoveStepTranscriptCommandHandler(
                new GroupExecutionRepository(context), _store, OneDay, clock)
            .Handle(new RemoveStepTranscriptCommand(step.GroupExecutionId, step.StepKey), CancellationToken.None)
            .AsTask());

    private async Task<GroupExecution> ExecutionAsync(Guid groupExecutionId)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(groupExecutionId))!;
    }

    private async Task<long> TokenAsync(Guid groupExecutionId) => (await ExecutionAsync(groupExecutionId)).ConcurrencyToken;

    private CompletedSteps Steps(OrchestratorDbContext context) => new(context, _store);

    private static WorkflowStepMoves Moves(OrchestratorDbContext context) =>
        new(new GroupExecutionRepository(context), new WorkflowRepository(context), new TestPrincipal(null));

    /// <summary>One request, committed as the pipeline commits it.</summary>
    private async Task SendAsync(Func<OrchestratorDbContext, Task> handle)
    {
        await using var context = _database.NewContext();
        await handle(context);
        await context.SaveChangesAsync();
    }

    /// <summary>The worker ending a step it worked, through its handler.</summary>
    private sealed class CompletedSteps(OrchestratorDbContext context, TranscriptStore store)
    {
        public Task CompleteAsync(WorkflowStepRef step) =>
            new CompleteWorkflowStepCommandHandler(
                    new GroupExecutionRepository(context),
                    new WorkflowRepository(context),
                    new StepTranscriptRecorder(store),
                    new TestPrincipal(null))
                .Handle(new CompleteWorkflowStepCommand(step.GroupExecutionId, step.StepKey), CancellationToken.None)
                .AsTask();
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
