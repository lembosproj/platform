using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// A published environment version built as publishing builds it (ADR012): its provision made, its turn taken, and
/// each level run as the worker runs it and recorded with what it published.
/// </summary>
/// <remarks>Each request is committed on its own, as the pipeline commits it.</remarks>
internal static class VersionProvisions
{
    public static ProvisionEnvironmentVersionCommandHandler Maker(OrchestratorDbContext context) =>
        new(new EnvironmentRepository(context), new EnvironmentInstanceRepository(context), new BlueprintRepository(context),
            new WorkflowRepository(context), new GroupExecutionRepository(context), new TestPrincipal(null));

    public static PassProvisionQueueCommandHandler Queue(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context), new GroupExecutionRepository(context), new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context), new TestPrincipal(null));

    public static InstanceWorkflowStarter Starter(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context), new GroupExecutionRepository(context),
            DeliveryScenario.PolicyCheck(context));

    /// <summary>Makes the provision of a published version, as its publish's trigger does, without taking its turn.</summary>
    /// <returns>The provision's id, or <see cref="Guid.Empty"/> where there was nothing to build.</returns>
    public static async Task<Guid> MakeAsync(OrchestratorDatabase database, Guid environmentId, Guid versionId)
    {
        await using var writing = database.NewContext();

        var id = await Maker(writing).Handle(
            new ProvisionEnvironmentVersionCommand(environmentId, versionId), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>Lets the environment's queue look, as a reached gate or an ending there asks it to.</summary>
    public static async Task PassQueueAsync(OrchestratorDatabase database, Guid environmentId)
    {
        await using var writing = database.NewContext();

        await Queue(writing).Handle(new PassProvisionQueueCommand(environmentId), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    /// <summary>Makes the provision of a published version and lets the queue look, which takes its turn if it is free.</summary>
    public static async Task<Guid> ProvisionAsync(OrchestratorDatabase database, Guid environmentId, Guid versionId)
    {
        var id = await MakeAsync(database, environmentId, versionId);
        await PassQueueAsync(database, environmentId);
        return id;
    }

    public static async Task<IReadOnlyList<GroupExecution>> GroupsAsync(OrchestratorDatabase database, Guid workflowId, int attempt = 1)
    {
        await using var reading = database.NewContext();

        return await new GroupExecutionRepository(reading).ListForAttemptAsync(workflowId, attempt);
    }

    public static async Task<GroupExecution> GroupAsync(OrchestratorDatabase database, Guid workflowId, string groupKey, int attempt = 1) =>
        (await GroupsAsync(database, workflowId, attempt)).Single(execution => execution.GroupKey == groupKey);

    /// <summary>
    /// Runs one level's steps as the worker would, records what it published, and advances the workflow, which reaches the
    /// levels after it. Its plan is <paramref name="plan"/>, or one thing to add.
    /// </summary>
    public static async Task BuildAsync(
        OrchestratorDatabase database, TranscriptStore store, Guid workflowId, string groupKey, string outputs, PlanReport? plan = null)
    {
        var executionId = (await GroupAsync(database, workflowId, groupKey)).Id;

        await using (var writing = database.NewContext())
        {
            var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
            var group = workflow.InstanceStepGroupOf(groupKey)!;
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{groupKey}-state")),
                null);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), null);
            execution.CompleteStep(group.PlanningStep, plan ?? new PlanReport(true, 1, 0, 0), null);
            execution.CompletePolicyStep(
                InstanceWorkflow.Keys.Policy,
                new EvaluatePolicyReport([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], []),
                null);
            execution.CompleteStep(
                group.ChangingStep, StepReport.EmptyFor(group.Steps.Single(step => step.Key == group.ChangingStep).Type)!, null);

            await writing.SaveChangesAsync();
        }

        await using (var writing = database.NewContext())
        {
            await new RecordOutputsCommandHandler(
                    new GroupExecutionRepository(writing),
                    new WorkflowRepository(writing),
                    new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing),
                    new EnvironmentRepository(writing),
                    new BlueprintRepository(writing),
                    new ExecutionTargetRepository(writing),
                    DeliveryScenario.Inputs(writing),
                    new StepTranscriptRecorder(store),
                    new TestPrincipal(null))
                .Handle(new RecordOutputsCommand(executionId, InstanceWorkflow.Keys.Outputs, outputs), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        await AdvanceAsync(database, workflowId);
    }

    /// <summary>Decides what the workflow's attempt does next, as a group's end asks.</summary>
    public static async Task AdvanceAsync(OrchestratorDatabase database, Guid workflowId, int attempt = 1)
    {
        await using var writing = database.NewContext();

        await new AdvanceWorkflowCommandHandler(
                new WorkflowRepository(writing),
                new GroupExecutionRepository(writing),
                WorkflowFixtures.CheckedSubjectResolver(writing),
                new SourceInterfaceRepository(writing),
                new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new TestPrincipal(null))
            .Handle(new AdvanceWorkflowCommand(workflowId, attempt), CancellationToken.None);

        await writing.SaveChangesAsync();
    }
}
