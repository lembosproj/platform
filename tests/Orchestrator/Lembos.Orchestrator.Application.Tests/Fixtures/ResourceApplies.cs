using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// A resource's apply at its placement, reached or brought to its policy step, for tests of a group's steps and of
/// what an approval or a failure tells people and systems. Built through the aggregates rather than the handlers, as
/// the worker's reports would leave it.
/// </summary>
internal static class ResourceApplies
{
    /// <summary>The scenario's resource placed in its slot, with no deployment yet. Committed.</summary>
    public static async Task<WorkloadInstance> PlaceResourceAsync(OrchestratorDatabase database, DeliveryScenario scenario)
    {
        var placement = WorkloadInstance.For(
            InstanceType.Resource,
            EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id),
            scenario.Environment.ToRef(),
            scenario.SlotInstance.Id,
            scenario.SlotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, null, null, null),
            scenario.OwnerId,
            scenario.ActorId);

        database.Context.WorkloadInstances.Add(placement);
        await database.Context.SaveChangesAsync();
        return placement;
    }

    /// <summary>
    /// An apply of <paramref name="placement"/>, asked for by <paramref name="requester"/>, its group reached: its first
    /// step is next. A person's apply has no gate, so the group is reached as it is made. Not committed.
    /// </summary>
    public static (ProvisionWorkflow Apply, GroupExecution Group) Reached(
        DeliveryScenario scenario, WorkloadInstance placement, Guid requester)
    {
        var apply = ProvisionWorkflow.For(
            EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id),
            [
                new ProvisionStepGroup(
                    InstanceType.Resource, placement.ToRef(), scenario.Environment.ToRef(), scenario.SlotName,
                    BlueprintToolType.Terraform, scenario.BlueprintVersionRef(), environmentVersionRef: null,
                    specVersionRef: null)
            ],
            requester);

        var group = new GroupExecution(apply, apply.LatestAttempt!, apply.InstanceStepGroups.Single(), requester);

        return (apply, group);
    }

    /// <summary>
    /// The scenario seeded with its resource placed, and an apply of it reached: the first step of its group, which
    /// works out the configuration. Committed. The simplest group the worker runs.
    /// </summary>
    public static async Task<(DeliveryScenario Scenario, WorkflowStepRef Resolve)> AppliedAsync(OrchestratorDatabase database)
    {
        var scenario = await DeliveryScenario.SeedAsync(database);
        var placement = await PlaceResourceAsync(database, scenario);
        var (apply, group) = Reached(scenario, placement, scenario.ActorId);

        database.Context.Workflows.Add(apply);
        database.Context.GroupExecutions.Add(group);
        await database.Context.SaveChangesAsync();

        return (scenario, new WorkflowStepRef(group.Id, InstanceWorkflow.Keys.Resolve));
    }

    /// <summary>
    /// The scenario's resource placed in its slot, and an apply of it, asked for by <paramref name="requester"/>, whose
    /// group has planned: its next step is its policy step, which judges the plan and asks for any approvals. Committed.
    /// </summary>
    public static async Task<(Guid WorkflowId, Guid GroupExecutionId)> PlannedAsync(
        OrchestratorDatabase database, DeliveryScenario scenario, Guid requester)
    {
        var placement = await PlaceResourceAsync(database, scenario);
        var (apply, group) = Reached(scenario, placement, requester);

        group.CompleteStep(
            InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(
                scenario.ExecutionTarget.ToRef(),
                new TerraformContext(new PlatformState(), $"{scenario.Environment.Id:N}/{scenario.SlotName}/resource", [])),
            null);
        group.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), null);
        group.CompleteStep(InstanceWorkflow.Keys.Plan, new PlanReport(true, 1, 0, 0, "sha256:plan"), null);

        database.Context.Workflows.Add(apply);
        database.Context.GroupExecutions.Add(group);
        await database.Context.SaveChangesAsync();

        return (apply.Id, group.Id);
    }

    /// <summary>Works out the configuration, as the group's first step does.</summary>
    public static async Task ResolveAsync(OrchestratorDatabase database, WorkflowStepRef step)
    {
        await using var context = database.NewContext();

        await new ResolveInstanceConfigurationCommandHandler(
                new GroupExecutionRepository(context),
                new WorkflowRepository(context),
                new EnvironmentRepository(context),
                new EnvironmentInstanceRepository(context),
                new WorkloadInstanceRepository(context),
                new ComponentRepository(context), new ResourceRepository(context),
                new BlueprintRepository(context),
                new ExecutionTargetRepository(context),
                new ArtifactRepository(context),
                DeliveryScenario.Inputs(context),
                new TestPrincipal(null))
            .Handle(new ResolveInstanceConfigurationCommand(step.GroupExecutionId, step.StepKey), CancellationToken.None);

        await context.SaveChangesAsync();
    }

    /// <summary>The policy <see cref="AsksOneApprover"/> finds asking: an approval is given for it.</summary>
    public static readonly Guid FourEyes = Guid.CreateVersion7();

    /// <summary>
    /// What an apply's policy step finds where one policy asks for one approver from <paramref name="scope"/>: a passing
    /// verdict that asks one person to agree.
    /// </summary>
    public static EvaluatePolicyReport AsksOneApprover(ApproverScope scope = ApproverScope.OwningGroupAndAbove) => new(
        [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
        [
            new PolicyEvaluation(
                FourEyes, FourEyes, "Four eyes", PolicyEvaluationPhase.BeforeDeploy, PolicyEnforcement.Enforce,
                "a second person agrees", PolicyOutcome.Pass, message: null, requiredApprovals: 1,
                approverScope: scope)
        ]);
}
