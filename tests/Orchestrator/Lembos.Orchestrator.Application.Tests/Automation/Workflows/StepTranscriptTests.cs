using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A step's transcript through its handlers (ADR013): kept chunk by chunk while the step runs, sealed when it ends, and
/// read by range.
/// </summary>
[TestClass]
public class StepTranscriptTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;
    private TranscriptStore _store = null!;
    private readonly RecordingChannel _channel = new();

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

    // Why: the stream and the record used to be two copies of one text, and only the record survived the work. A
    // chunk is now the record, so the line between "kept" and "only shown" is the step's own status.
    [TestMethod]
    public async Task AChunkForARunningStepIsKept_AndOneForAnotherGroupIsOnlyPublished()
    {
        // Given
        var init = await RunningAsync();

        // When
        await AppendAsync(init, 1, "Creating...\n");
        await AppendAsync(init with { GroupExecutionId = Guid.CreateVersion7() }, 2, "somebody else's work\n");

        // Then
        Assert.HasCount(2, _channel.Published);
        Assert.AreEqual("Creating...\n", (await ReadAsync(init))!.Text);
    }

    // Why: the step holds a reference and totals rather than text. It closes with what streamed — not the executor's
    // own account, which is only for a phase that streamed nothing.
    [TestMethod]
    public async Task ClosingAStep_SealsWhatStreamed_AndTheStepHoldsAReference()
    {
        // Given
        var init = await RunningAsync();
        await AppendAsync(init, 1, "Initializing the backend...\n");
        await AppendAsync(init, 2, "Terraform has been successfully initialized!\n");

        // When
        await SendAsync(context => Complete(context, init, output: "the executor's own account"));

        // Then
        var step = await StepAsync(init);
        Assert.AreEqual(StepStatus.Succeeded, step.Status);
        Assert.StartsWith("file:", step.Transcript!.Reference);
        Assert.AreEqual(2, step.Transcript.Lines);

        var read = (await ReadAsync(init))!;
        Assert.AreEqual("Initializing the backend...\nTerraform has been successfully initialized!\n", read.Text);
        Assert.IsTrue(read.IsComplete);

        // A chunk after the close is the end of somebody else's story: published, not kept.
        await AppendAsync(init, 3, "late\n");
        Assert.AreEqual(
            "Initializing the backend...\nTerraform has been successfully initialized!\n", (await ReadAsync(init))!.Text);
    }

    // Why: a page opened mid-apply reads what the step printed so far from the store, and the read says where it got
    // to so the live stream supplies the rest without a seam.
    [TestMethod]
    public async Task APageOpenedMidStep_ReadsTheHeadAndWhereItGotTo()
    {
        // Given
        var init = await RunningAsync();
        await AppendAsync(init, 1, "Refreshing state...\n");
        await AppendAsync(init, 2, "Creating...\n");

        // When
        var read = (await ReadAsync(init))!;

        // Then
        Assert.AreEqual("Refreshing state...\nCreating...\n", read.Text);
        Assert.IsFalse(read.IsComplete);
        Assert.AreEqual(new TranscriptPosition(1, 2), read.Through);
    }

    // Why: a check's transcript says what its subject answered, as its report does. Read by the step's id alone, it would
    // reach a reader the subject's own page turns away.
    [TestMethod]
    public async Task ACheckStepsTranscript_IsNull_ToAReaderWithoutItsSubjectsReadPermission()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var target = TestData.ExecutionTarget(owner.Id, actor.Id);
        _database.Context.ExecutionTargets.Add(target);
        await _database.Context.SaveChangesAsync();

        var probe = WorkflowFixtures.Save(
            _database.Context, CheckConnectionWorkflow.For(target, createdById: null),
            CheckConnectionWorkflow.GroupKeys.Target, CheckConnectionWorkflow.StepKeys.Probe);
        await SendAsync(async context =>
            (await new GroupExecutionRepository(context).GetAsync(probe.GroupExecutionId))!.StartStep(probe.StepKey, null));

        var stepId = (await StepAsync(probe)).Id;
        await SendAsync(context => new AppendExecutionLogCommandHandler(_channel, new GroupExecutionRepository(context), _store)
            .Handle(new AppendExecutionLogCommand(probe.GroupExecutionId, stepId, 1, "Assuming the role...\n"), CancellationToken.None)
            .AsTask());

        // When
        var withoutIt = await ReadAsync(probe, new TestPrincipal(null) { Permissions = [Permission.AutomationWorkflowsRead] });
        var withIt = await ReadAsync(probe, new TestPrincipal(null)
        {
            Permissions = [Permission.AutomationWorkflowsRead, Permission.InfrastructureExecutionTargetsRead]
        });

        // Then
        Assert.IsNull(withoutIt);
        Assert.AreEqual("Assuming the role...\n", withIt!.Text);
    }

    // ── Helpers ──

    /// <summary>An apply whose configuration was worked out and whose workspace step the worker started.</summary>
    private async Task<WorkflowStepRef> RunningAsync()
    {
        var (_, resolve) = await ResourceApplies.AppliedAsync(_database);
        await ResourceApplies.ResolveAsync(_database, resolve);
        var init = resolve with { StepKey = InstanceWorkflow.Keys.Init };

        await SendAsync(context => new StartWorkflowStepCommandHandler(
                new WorkflowStepMoves(
                    new GroupExecutionRepository(context), new WorkflowRepository(context), new TestPrincipal(null)))
            .Handle(new StartWorkflowStepCommand(init.GroupExecutionId, init.StepKey), CancellationToken.None).AsTask());

        return init;
    }

    private async Task AppendAsync(WorkflowStepRef step, int sequence, string text)
    {
        var stepId = (await StepAsync(step with { GroupExecutionId = (await AnyAsync()).Id })).Id;

        await SendAsync(context => new AppendExecutionLogCommandHandler(_channel, new GroupExecutionRepository(context), _store)
            .Handle(new AppendExecutionLogCommand(step.GroupExecutionId, stepId, sequence, text), CancellationToken.None)
            .AsTask());
    }

    /// <summary>The step's transcript as <paramref name="reader"/>, or nobody in particular, reads it.</summary>
    private async Task<TranscriptSlice?> ReadAsync(WorkflowStepRef step, ICurrentPrincipal? reader = null)
    {
        var stepId = (await StepAsync(step)).Id;
        await using var reading = _database.NewContext();

        return await new GetStepTranscriptQueryHandler(
                new GroupExecutionRepository(reading), new WorkflowRepository(reading),
                DeliveryScenario.ActivitySubjects(reading, reader), _store)
            .Handle(new GetStepTranscriptQuery(stepId), CancellationToken.None);
    }

    private Task Complete(OrchestratorDbContext context, WorkflowStepRef step, string? output = null) =>
        new CompleteWorkflowStepCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(new CompleteWorkflowStepCommand(step.GroupExecutionId, step.StepKey, output), CancellationToken.None)
            .AsTask();

    private async Task<StepExecution> StepAsync(WorkflowStepRef step)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(step.GroupExecutionId))!.FindStep(step.StepKey)!;
    }

    /// <summary>The execution of the one instance step group the test made, beside its gate's.</summary>
    private async Task<GroupExecution> AnyAsync()
    {
        await using var reading = _database.NewContext();
        return reading.GroupExecutions.Single(execution => execution.GroupKey != InstanceWorkflow.Keys.Gate);
    }

    /// <summary>One request, committed as the pipeline commits it.</summary>
    private async Task SendAsync(Func<OrchestratorDbContext, Task> handle)
    {
        await using var context = _database.NewContext();
        await handle(context);
        await context.SaveChangesAsync();
    }

    private sealed class RecordingChannel : IExecutionLogChannel
    {
        public List<ExecutionLogChunk> Published { get; } = [];

        public Task PublishAsync(ExecutionLogChunk chunk, CancellationToken ct = default)
        {
            Published.Add(chunk);
            return Task.CompletedTask;
        }
    }
}
