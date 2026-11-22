using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A drift check: one group at a component's or a resource's instance that resolves what stands, prepares the tool's
/// workspace and asks it what changed outside it, and changes nothing (ADR005, ADR012).
/// </summary>
[TestClass]
public class DriftCheckWorkflowTests
{
    private static readonly EntityRef Resource = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static DriftCheckStepGroup Group(InstanceType level = InstanceType.Resource) =>
        new(level,
            EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            Environment,
            "eu-west",
            BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            specVersionRef: null);

    private static WorkloadInstance Placement(BlueprintToolType tool = BlueprintToolType.Terraform, bool deployed = true)
    {
        var desired = new DesiredState(
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null, null, null);
        var instance = WorkloadInstance.For(
            InstanceType.Resource, Resource, Environment, Guid.CreateVersion7(), "eu-west", desired, Guid.CreateVersion7(), null);

        if (!deployed)
            return instance;

        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef, null, null, HealthStatus.Healthy, "execution-agent"),
            DateTimeOffset.UtcNow);

        ToolContext context = tool == BlueprintToolType.Helm
            ? new HelmContext("orders", "team-a")
            : new TerraformContext(TerraformState.Platform, "env/eu-west/resource", []);

        instance.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                desired.BlueprintVersionRef, tool, context, null, null, null, null, null, []),
            rollsBack: false,
            null);

        return instance;
    }

    // Why: a drift check asks and changes nothing, so it has no policy step to hold it and no step that would apply; a
    // group laid out with a plan's steps would wait for approval or try to apply what it read.
    [TestMethod]
    public void ADriftCheck_ResolvesPreparesAndAsks_AndHasNoStepThatChangesAnything()
    {
        // Given / When
        var check = DriftCheckWorkflow.For(Resource, Group(), Guid.CreateVersion7());

        // Then
        Assert.AreEqual(WorkflowType.DriftCheck, check.Type);
        Assert.IsNull(check.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreSequenceEqual(
            [WorkflowStepType.ResolveConfiguration, WorkflowStepType.Init, WorkflowStepType.CheckDrift],
            check.Check.Steps.Select(step => step.Type).ToList());
        Assert.AreEqual("Check slot eu-west for drift", check.Check.Label);
        Assert.IsEmpty(check.PolicyCheckpointsOf(check.Check.Key, InstanceWorkflow.Keys.Drift));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => _ = check.Check.ChangingStep);
    }

    // Why: what drifts here is what a workload's tool left at its placement. An environment's levels have drift of
    // their own, and a check laid out for one would be listed on a page that never shows it.
    [TestMethod]
    public void ADriftCheck_IsOfAComponentsOrAResourcesInstance_AndNothingElse()
    {
        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Group(InstanceType.Slot));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            DriftCheckWorkflow.For(EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), Group(), null));
    }

    // Why: the Portal offers Check for drift, and the request refuses it, from this one rule; two copies would let the
    // page offer a check the server refuses, or hide one it would take.
    [TestMethod]
    public void RefusalAt_SaysWhyWhereNothingStands_AndNothingWhereAModuleOrAChartDid()
    {
        // Given / When / Then
        Assert.AreEqual(
            "Nothing stands at 'orders' to check for drift.", DriftCheckWorkflow.RefusalAt(Placement(deployed: false), "at 'orders'"));
        Assert.IsNull(DriftCheckWorkflow.RefusalAt(Placement(BlueprintToolType.Helm)));
        Assert.IsNull(DriftCheckWorkflow.RefusalAt(Placement()));
    }
}
