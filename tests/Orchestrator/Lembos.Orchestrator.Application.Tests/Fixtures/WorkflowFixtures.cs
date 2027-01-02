using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// Workflows as handler tests need them: the check steps a recording reaches, the subjects a check is made for, a check
/// made and saved, and what passes release destinations.
/// </summary>
internal static class WorkflowFixtures
{
    public static CheckStepResolver CheckStepResolver(OrchestratorDbContext context) =>
        new(new GroupExecutionRepository(context), new WorkflowRepository(context));

    public static CheckedSubjectResolver CheckedSubjectResolver(OrchestratorDbContext context) =>
        new(new ExecutionTargetRepository(context), new CredentialRepository(context), new BlueprintRepository(context));

    /// <summary>What makes a published resource version's release, as its trigger runs it.</summary>
    public static ReleaseResourceVersionCommandHandler ResourceReleaseMaker(OrchestratorDbContext context) =>
        new(new ResourceRepository(context),
            new InstanceSpecRepository(context),
            new ComponentRepository(context),
            new SoftwareSystemRepository(context),
            new BlueprintRepository(context),
            new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new PlacementRuleRepository(context),
            new WorkloadInstanceRepository(context),
            new StateFileRepository(context),
            new WorkflowRepository(context),
            new GroupExecutionRepository(context));

    /// <summary>What passes release destinations, as its trigger runs it: as the platform.</summary>
    public static PassReleaseDestinationsCommandHandler ReleaseDestinationsPasser(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context),
            new GroupExecutionRepository(context),
            new InstanceSpecRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new SoftwareSystemRepository(context),
            new BlueprintRepository(context),
            new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new PlacementRuleRepository(context),
            new WorkloadInstanceRepository(context),
            new ExecutionTargetRepository(context),
            new ArtifactRepository(context),
            DeliveryScenario.PromotionPolicy(context),
            DeliveryScenario.PolicyCheck(context),
            new EnvironmentBuildCheck(new WorkflowRepository(context), new GroupExecutionRepository(context)),
            new DependencyBuildCheck(
                new WorkflowRepository(context), new GroupExecutionRepository(context), new WorkloadInstanceRepository(context),
                new ComponentRepository(context), new ResourceRepository(context)),
            DeliveryScenario.Approvers(context),
            new TestPrincipal(PlatformPrincipal.Id));

    /// <summary>
    /// Saves <paramref name="check"/> with a group execution per group, as the trigger that makes a check does, and
    /// returns the step of <paramref name="groupKey"/> named <paramref name="stepKey"/>.
    /// </summary>
    public static WorkflowStepRef Save(OrchestratorDbContext context, Workflow check, string groupKey, string stepKey)
    {
        context.Workflows.Add(check);

        GroupExecution? asked = null;

        foreach (var group in check.Groups)
        {
            var execution = new GroupExecution(check, check.LatestAttempt!, group, createdById: null);
            context.GroupExecutions.Add(execution);

            if (group.Key == groupKey)
                asked = execution;
        }

        context.SaveChanges();
        return new WorkflowStepRef(asked!.Id, stepKey);
    }
}
