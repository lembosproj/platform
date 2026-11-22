using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// An instance step group's steps through their handlers (ADR012), on a resource's apply: the first step works out the
/// configuration when the group starts, the worker plans, and the group can only use the targets its first step chose.
/// </summary>
[TestClass]
public class ProvisionHandlerTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;
    private TranscriptStore _store = null!;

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

    // ── The group's steps ──

    // Why: the later steps, the sessions and the state access all read what the first step recorded. Without it, each of
    // them would have to work out the configuration again, and might get a different answer.
    [TestMethod]
    public async Task TheFirstStep_RecordsTheTargetAndTheToolsConfiguration()
    {
        // Given
        var (scenario, step) = await AppliedAsync();

        // When
        await ResolveAsync(step);

        // Then
        var resolve = await StepAsync(step);
        Assert.AreEqual(StepStatus.Succeeded, resolve.Status);
        var report = Assert.IsInstanceOfType<ResolveConfigurationReport>(resolve.Report);
        Assert.AreEqual(scenario.ExecutionTarget.ToRef(), report.ExecutionTargetRef);
        var context = Assert.IsInstanceOfType<TerraformContext>(report.ToolContext);
        StringAssert.EndsWith(context.StateAddress, scenario.Resource.Id.ToString("N"));
    }

    // Why: when the configuration cannot be worked out, the step fails with the reason and the worker stops. If the
    // command failed instead, Temporal would send it again and again.
    [TestMethod]
    public async Task AConfigurationThatCannotBeWorkedOut_FailsTheStep_WithTheReason()
    {
        // Given
        var (scenario, step) = await AppliedAsync();

        await using (var writing = _database.NewContext())
        {
            var target = await writing.ExecutionTargets
                .SingleAsync(each => each.Id == scenario.ExecutionTarget.Id);
            target.Decommission(scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        await ResolveAsync(step);

        // Then
        var resolve = await StepAsync(step);
        Assert.AreEqual(StepStatus.Failed, resolve.Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(resolve.Error));
    }

    // Why: a module's input values depend on the configuration. Read before it is worked out, they would be for a
    // target nobody chose.
    [TestMethod]
    public async Task TheInputValues_AreAvailableOnlyAfterTheFirstStep()
    {
        // Given
        var (_, step) = await AppliedAsync();

        // When / Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => InputsAsync(step.GroupExecutionId));

        await ResolveAsync(step);
        var inputs = await InputsAsync(step.GroupExecutionId);

        Assert.IsFalse(string.IsNullOrWhiteSpace(inputs.ValuesJson));
    }

    // Why: both halves call the module with the inputs, and the deployment records what it was applied with. Worked out
    // again by each, a dependency's outputs changing between the plan and the apply would apply values nobody approved.
    [TestMethod]
    public async Task TheInputValues_AreWorkedOutOnceByTheFirstStep_AndServedAsItRecordedThem()
    {
        // Given
        var (_, step) = await AppliedAsync();

        // When
        await ResolveAsync(step);
        var served = await InputsAsync(step.GroupExecutionId);

        // Then
        var report = Assert.IsInstanceOfType<ResolveConfigurationReport>((await StepAsync(step)).Report);
        Assert.IsNotNull(report.Inputs);
        Assert.AreEqual(report.Inputs.ValuesJson, served.ValuesJson);
        Assert.AreSequenceEqual(report.Inputs.OutputNames, served.OutputNames);
        Assert.AreSequenceEqual(report.Inputs.Unresolved, served.Unresolved);
    }

    // Why: what a plan printed is its transcript, and its counts are its report. When Temporal delivers the recording
    // again (ADR007), it must not seal the transcript twice or change the group's token.
    [TestMethod]
    public async Task APlan_IsRecordedWithItsTranscript_Once()
    {
        // Given
        var (_, step) = await AppliedAsync();
        await ResolveAsync(step);
        var init = step with { StepKey = InstanceWorkflow.Keys.Init };
        var plan = step with { StepKey = InstanceWorkflow.Keys.Plan };

        await SendAsync(context => Steps(context).CompleteAsync(init));
        await SendAsync(context => new StartWorkflowStepCommandHandler(Moves(context))
            .Handle(new StartWorkflowStepCommand(plan.GroupExecutionId, plan.StepKey), CancellationToken.None).AsTask());

        var planned = await StepAsync(plan);
        await SendAsync(context => new AppendExecutionLogCommandHandler(
                new DiscardedExecutionLogChannel(), new GroupExecutionRepository(context), _store)
            .Handle(new AppendExecutionLogCommand(plan.GroupExecutionId, planned.Id, 1, "Plan: 1 to add.\n"), CancellationToken.None)
            .AsTask());

        // When
        await SendAsync(context => Steps(context).RecordPlanAsync(plan, hasChanges: true));
        var token = await TokenAsync(plan.GroupExecutionId);
        await SendAsync(context => Steps(context).RecordPlanAsync(plan, hasChanges: true));

        // Then
        var recorded = await StepAsync(plan);
        Assert.AreEqual(StepStatus.Succeeded, recorded.Status);
        Assert.AreEqual(new PlanReport(true, 1, 0, 0), recorded.Report);
        Assert.IsNotNull(recorded.Transcript);
        Assert.AreEqual(token, await TokenAsync(plan.GroupExecutionId));
    }

    // Why: a session contains a usable secret. A group that could open one on a target its first step did not choose
    // could reach an account nobody chose for it.
    [TestMethod]
    public async Task AGroup_OpensSessionsOnlyOnTheTargetsItsFirstStepChose()
    {
        // Given
        var (scenario, step) = await AppliedAsync();
        await ResolveAsync(step);

        await using var reading = _database.NewContext();
        var steps = new CheckStepResolver(new GroupExecutionRepository(reading), new WorkflowRepository(reading));

        // When / Then
        await steps.EnsureSessionAllowedAsync(step, scenario.ExecutionTarget.ToRef(), CancellationToken.None);

        var elsewhere = EntityRef.To(scenario.ExecutionTarget.ToRef().Type, Guid.CreateVersion7());
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => steps.EnsureSessionAllowedAsync(step, elsewhere, CancellationToken.None).AsTask());
        Assert.Contains("does not use", refused.Message);
    }

    // ── Helpers ──

    private Task<(DeliveryScenario Scenario, WorkflowStepRef Resolve)> AppliedAsync() =>
        ResourceApplies.AppliedAsync(_database);

    private Task ResolveAsync(WorkflowStepRef step) => ResourceApplies.ResolveAsync(_database, step);

    private async Task<InstanceInputsModel> InputsAsync(Guid groupExecutionId)
    {
        await using var reading = _database.NewContext();

        return await new GetInstanceInputsQueryHandler(
                new GroupExecutionRepository(reading), new WorkflowRepository(reading), DeliveryScenario.Inputs(reading))
            .Handle(new GetInstanceInputsQuery(groupExecutionId), CancellationToken.None);
    }

    private PlaceSteps Steps(OrchestratorDbContext context) => new(context, _store);

    private static WorkflowStepMoves Moves(OrchestratorDbContext context) =>
        new(new GroupExecutionRepository(context), new WorkflowRepository(context), new TestPrincipal(null));

    private async Task<StepExecution> StepAsync(WorkflowStepRef step)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(step.GroupExecutionId))!.FindStep(step.StepKey)!;
    }

    private async Task<long> TokenAsync(Guid groupExecutionId)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(groupExecutionId))!.ConcurrencyToken;
    }

    /// <summary>One request, committed as the pipeline commits it.</summary>
    private async Task SendAsync(Func<OrchestratorDbContext, Task> handle)
    {
        await using var context = _database.NewContext();
        await handle(context);
        await context.SaveChangesAsync();
    }

    /// <summary>The worker's reports on an instance step group's steps, each sent through its handler.</summary>
    private sealed class PlaceSteps(OrchestratorDbContext context, TranscriptStore store)
    {
        private readonly StepTranscriptRecorder _transcripts = new(store);

        public Task CompleteAsync(WorkflowStepRef step) =>
            new CompleteWorkflowStepCommandHandler(
                    new GroupExecutionRepository(context), new WorkflowRepository(context), _transcripts, new TestPrincipal(null))
                .Handle(new CompleteWorkflowStepCommand(step.GroupExecutionId, step.StepKey), CancellationToken.None).AsTask();

        public Task RecordPlanAsync(WorkflowStepRef step, bool hasChanges) =>
            new RecordPlanCommandHandler(
                    new GroupExecutionRepository(context), new WorkflowRepository(context), _transcripts, new TestPrincipal(null))
                .Handle(new RecordPlanCommand(step.GroupExecutionId, step.StepKey, hasChanges, hasChanges ? 1 : 0, 0, 0),
                    CancellationToken.None).AsTask();
    }
}
