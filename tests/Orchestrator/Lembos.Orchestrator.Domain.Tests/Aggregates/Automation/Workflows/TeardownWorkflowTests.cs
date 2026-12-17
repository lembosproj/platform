using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A teardown: a group per placement that waits out its grace, plans the destroy, asks on-plan and decommission policy
/// of it and waits there for the approvals policy asks for, destroys and ends the placement (ADR012).
/// </summary>
[TestClass]
public class TeardownWorkflowTests
{
    private static readonly EntityRef Resource = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly Guid Requester = Guid.CreateVersion7();

    private static TeardownStepGroup Group(
        BlueprintToolType tool = BlueprintToolType.Terraform,
        TimeSpan? grace = null,
        InstanceType level = InstanceType.Resource,
        bool snapshot = false) =>
        new(level,
            EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            Environment,
            "eu",
            tool,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            specVersionRef: null,
            grace,
            snapshot);

    private static TeardownWorkflow Teardown(TeardownStepGroup group) =>
        TeardownWorkflow.For(Resource, [group], "  Moving to the shared account.  ", Requester);

    // Why: a destroy is judged by decommission policy, on the plan of what it destroys, so the approvals it asks for are
    // given on that plan. A policy step that asked before-deploy policy would hold a teardown to the rules for shipping
    // something.
    [TestMethod]
    public void ATeardown_HasNoGate_AndEachGroupsPolicyStepAsksOnPlanAndBeforeTeardownPolicy()
    {
        // Given / When
        var teardown = Teardown(Group());

        // Then
        Assert.AreEqual(WorkflowType.Teardown, teardown.Type);
        Assert.AreEqual(PolicyEvaluationPhase.BeforeTeardown, teardown.GatePhase);
        Assert.IsNull(teardown.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown],
            teardown.PolicyCheckpointsOf(teardown.InstanceStepGroups.Single().Key, InstanceWorkflow.Keys.Policy));
        Assert.AreEqual("Moving to the shared account.", teardown.Reason);
    }

    // Why: the steps are fixed when the workflow is made, so what the worker runs and what a reader sees are the same.
    // The grace comes first only where retention gives one.
    [TestMethod]
    public void ATerraformTeardown_WaitsOutItsGrace_PlansTheDestroy_Destroys_AndEndsTheInstance()
    {
        // Given / When
        var group = Teardown(Group(grace: TimeSpan.FromDays(3))).InstanceStepGroups.Single();

        // Then
        Assert.AreSequenceEqual(
            [
                InstanceWorkflow.Keys.Grace, InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Plan,
                InstanceWorkflow.Keys.Policy, InstanceWorkflow.Keys.Destroy, InstanceWorkflow.Keys.Decommission
            ],
            [.. group.Steps.Select(step => step.Key)]);
        Assert.AreEqual(InstanceWorkflow.Keys.Plan, group.PlanningStep);
        Assert.AreEqual(InstanceWorkflow.Keys.Destroy, group.ChangingStep);
        Assert.AreEqual(InstanceWorkflow.Keys.Decommission, group.ReadingStep);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Policy], group.FindStep(InstanceWorkflow.Keys.Destroy)!.DependsOn);
        Assert.IsEmpty(group.DependsOn);
    }

    [TestMethod]
    public void AHelmTeardown_ComparesAndUninstalls_WithNoGraceWhereNoneIsGiven()
    {
        // Given / When
        var group = Teardown(Group(BlueprintToolType.Helm, level: InstanceType.Component)).InstanceStepGroups.Single();

        // Then
        Assert.AreSequenceEqual(
            [
                InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Diff, InstanceWorkflow.Keys.Policy,
                InstanceWorkflow.Keys.Uninstall, InstanceWorkflow.Keys.Decommission
            ],
            [.. group.Steps.Select(step => step.Key)]);
        Assert.AreEqual(InstanceWorkflow.Keys.Uninstall, group.ChangingStep);
        Assert.AreEqual("Tear down in slot eu", group.Label);
    }

    // Why: only a resource's module is handed retention.snapshotBeforeDestroy; a component is pods, and asking it to
    // snapshot would be a promise nothing keeps.
    [TestMethod]
    public void ASnapshot_IsRefusedForAnythingButAResource()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Group(level: InstanceType.Component, snapshot: true));
        Assert.IsTrue(Group(snapshot: true).SnapshotBeforeDestroy);
    }

    // Why: the reason is what the history says about why something was destroyed. A teardown without one leaves the
    // audit log with nothing to answer the question it is read for.
    [TestMethod]
    public void ATeardown_WithoutAReason_IsRefused()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => TeardownWorkflow.For(Resource, [Group()], "  ", Requester));
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => TeardownWorkflow.For(Resource, [Group()], new string('x', TeardownWorkflow.MaxReasonLength + 1), Requester));
    }

    // Why: the grace is counted from when the group is reached, so a retry waits it out again. The reached event says
    // when it ends, which is when the trigger that passes it may run; nothing passes it before then.
    [TestMethod]
    public void AGroupWithAGrace_WaitsWhenReached_AndPassesOnlyOnceItsTimeHasCome()
    {
        // Given
        var teardown = Teardown(Group(grace: TimeSpan.FromHours(2)));

        // When: it follows no other group, so it is reached as it is made
        var group = new GroupExecution(teardown, teardown.LatestAttempt!, teardown.InstanceStepGroups.Single(), Requester);

        // Then
        var notBefore = group.NotBefore!.Value;
        Assert.AreEqual(StepStatus.Waiting, group.FindStep(InstanceWorkflow.Keys.Grace)!.Status);
        Assert.AreEqual(notBefore, group.DomainEvents!.OfType<GroupExecutionReachedDomainEvent>().Single().NotBefore);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => group.PassGrace(notBefore.AddMinutes(-1), null));

        group.PassGrace(notBefore, null);
        Assert.AreEqual(StepStatus.Succeeded, group.FindStep(InstanceWorkflow.Keys.Grace)!.Status);
        Assert.AreEqual(new AwaitGraceReport(notBefore), group.FindStep(InstanceWorkflow.Keys.Grace)!.Report);
    }
    // Why: a person may end a grace early, but the audit log must say who did and why; and skipping it must start the
    // plan half exactly as passing it does, or the teardown would wait for a trigger that never comes.
    [TestMethod]
    public void SkipGrace_WhileItWaits_PassesTheStepWithTheReasonAndRaisesAnAuditedEvent()
    {
        // Given
        var teardown = Teardown(Group(grace: TimeSpan.FromHours(2)));
        var group = new GroupExecution(teardown, teardown.LatestAttempt!, teardown.InstanceStepGroups.Single(), Requester);
        group.ClearDomainEvents();

        // When
        group.SkipGrace("  Nothing was ever built there.  ", Requester);

        // Then
        var grace = group.FindStep(InstanceWorkflow.Keys.Grace)!;
        Assert.AreEqual(StepStatus.Skipped, grace.Status);
        Assert.AreEqual("Grace skipped: Nothing was ever built there.", grace.Reason);
        Assert.AreEqual(new AwaitGraceReport(group.NotBefore!.Value), grace.Report);
        Assert.AreEqual("Nothing was ever built there.",
            group.DomainEvents!.OfType<GroupExecutionGraceSkippedDomainEvent>().Single().Reason);
        Assert.AreEqual(nameof(StepStatus.Skipped),
            group.DomainEvents!.OfType<StepExecutionChangedDomainEvent>().Single().Status);
    }

    // Why: skipping is idempotent for a retried request, and the trigger that passes the grace on time must change
    // nothing once a person skipped it, or the plan half would start twice.
    [TestMethod]
    public void SkipGrace_AskedAgain_OrPassedOnTimeAfterwards_ChangesNothing()
    {
        // Given
        var teardown = Teardown(Group(grace: TimeSpan.FromHours(2)));
        var group = new GroupExecution(teardown, teardown.LatestAttempt!, teardown.InstanceStepGroups.Single(), Requester);
        group.SkipGrace("Not needed.", Requester);
        group.ClearDomainEvents();

        // When
        group.SkipGrace("Not needed.", Requester);
        group.PassGrace(group.NotBefore!.Value, null);

        // Then
        Assert.IsEmpty(group.DomainEvents ?? []);
        Assert.AreEqual(StepStatus.Skipped, group.FindStep(InstanceWorkflow.Keys.Grace)!.Status);
    }

    // Why: a skip without a reason leaves the audit log unable to say why data was destroyed early, and a group with
    // no grace, or one whose grace ended, has nothing a person could skip.
    [TestMethod]
    public void SkipGrace_WithoutAReason_WithNoGrace_OrOnceItEnded_IsRefused()
    {
        // Given
        var graced = Teardown(Group(grace: TimeSpan.FromHours(2)));
        var waiting = new GroupExecution(graced, graced.LatestAttempt!, graced.InstanceStepGroups.Single(), Requester);
        var ungraced = Teardown(Group());
        var none = new GroupExecution(ungraced, ungraced.LatestAttempt!, ungraced.InstanceStepGroups.Single(), Requester);
        var ended = new GroupExecution(graced, graced.LatestAttempt!, graced.InstanceStepGroups.Single(), Requester);
        ended.PassGrace(ended.NotBefore!.Value, null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => waiting.SkipGrace("  ", Requester));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => none.SkipGrace("Not needed.", Requester));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ended.SkipGrace("Not needed.", Requester));
    }
}
