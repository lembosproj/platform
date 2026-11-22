using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>What a piece of work plans to change, summed from its plans and diffs: the one rule every page reads.</summary>
[TestClass]
public class ChangeCountsTests
{
    private static readonly EntityRef Resource = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly Guid Requester = Guid.CreateVersion7();

    // Why: work that has not planned yet is not work that changes nothing. Read as zero, a list would show a running
    // update as harmless before it had looked.
    [TestMethod]
    public void WorkThatHasNotPlannedYet_CountsNothing_RatherThanNoChanges()
    {
        // Given
        var group = Reached(BlueprintToolType.Terraform);

        // When
        var counted = ChangeCounts.Of(group.Steps);

        // Then
        Assert.IsNull(counted);
    }

    [TestMethod]
    public void APlan_IsCountedByKind()
    {
        // Given
        var group = Reached(BlueprintToolType.Terraform);
        Prepared(group);

        // When
        group.CompleteStep(Keys.Plan, new PlanReport(true, 2, 1, 1), Requester);

        // Then
        Assert.AreEqual(new ChangeCounts(2, 1, 1, IsComplete: true), ChangeCounts.Of(group.Steps));
    }

    [TestMethod]
    public void APlanWithNoChanges_CountsNone_AndIsComplete()
    {
        // Given
        var group = Reached(BlueprintToolType.Terraform);
        Prepared(group);

        // When
        group.CompleteStep(Keys.Plan, new PlanReport(false, null, null, null), Requester);

        // Then
        var counted = ChangeCounts.Of(group.Steps)!;
        Assert.IsTrue(counted.IsNone);
    }

    // Why: a chart's diff counts the objects it changes without saying which it adds or removes. Counted as changes and
    // read as complete, the counts would claim nothing is added or removed.
    [TestMethod]
    public void AChartsDiffThatDoesNotNameItsObjects_CountsThemAsChanges_AndSaysTheCountIsNotComplete()
    {
        // Given
        var group = Reached(BlueprintToolType.Helm);
        Prepared(group);
        group.CompleteStep(Keys.Render, new RenderReport(), Requester);

        // When
        group.CompleteStep(Keys.Diff, new DiffReport(true, 3), Requester);

        // Then
        Assert.AreEqual(new ChangeCounts(0, 3, 0, IsComplete: false), ChangeCounts.Of(group.Steps));
    }

    [TestMethod]
    public void AChartsDiffThatNamesEveryObject_CountsEachByWhatHappensToIt()
    {
        // Given
        var group = Reached(BlueprintToolType.Helm);
        Prepared(group);
        group.CompleteStep(Keys.Render, new RenderReport(), Requester);

        // When
        group.CompleteStep(
            Keys.Diff,
            new DiffReport(true, 3, Changes:
            [
                new PlannedChange("shop/ConfigMap/checkout", ChangeAction.Create),
                new PlannedChange("shop/Deployment/checkout", ChangeAction.Update),
                new PlannedChange("shop/Service/checkout", ChangeAction.Delete)
            ]),
            Requester);

        // Then
        Assert.AreEqual(new ChangeCounts(1, 1, 1, IsComplete: true), ChangeCounts.Of(group.Steps));
    }

    [TestMethod]
    public void CountsMatch_OnlyWhenBothAreCompleteAndEqual()
    {
        // Given
        var counted = new ChangeCounts(1, 0, 0, IsComplete: true);

        // When / Then
        Assert.IsTrue(counted.Matches(new ChangeCounts(1, 0, 0, IsComplete: true)));
        Assert.IsFalse(counted.Matches(new ChangeCounts(0, 1, 0, IsComplete: true)));
        Assert.IsFalse(counted.Matches(new ChangeCounts(1, 0, 0, IsComplete: false)));
        Assert.IsFalse(counted.Matches(null));
        Assert.AreEqual(new ChangeCounts(2, 0, 0, IsComplete: false), counted + new ChangeCounts(1, 0, 0, IsComplete: false));
    }

    /// <summary>A resource's apply with <paramref name="tool"/>, whose group is reached as it is made.</summary>
    private static GroupExecution Reached(BlueprintToolType tool)
    {
        var provision = ProvisionWorkflow.For(
            Resource,
            [
                new ProvisionStepGroup(
                    InstanceType.Resource,
                    EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
                    Environment,
                    "eu",
                    tool,
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                    environmentVersionRef: null,
                    specVersionRef: null)
            ],
            Requester);

        return new GroupExecution(provision, provision.LatestAttempt!, provision.InstanceStepGroups.Single(), Requester);
    }

    private static void Prepared(GroupExecution group)
    {
        group.CompleteStep(Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "state")), Requester);
        group.CompleteStep(Keys.Init, new InitReport(), Requester);
    }
}
