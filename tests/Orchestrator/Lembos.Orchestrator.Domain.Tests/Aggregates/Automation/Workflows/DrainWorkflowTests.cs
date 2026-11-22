using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A slot's drain: a drain step group that waits for the slot to empty, holding it, then — unless the slot is kept — the
/// teardown of its slot level, or for a slot with no level, the drain ending the slot itself (ADR012).
/// </summary>
[TestClass]
public class DrainWorkflowTests
{
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly EntityRef Slot = EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7());
    private static readonly Guid Requester = Guid.CreateVersion7();

    private static TeardownStepGroup SlotLevel(DrainStepGroup drain) =>
        new(InstanceType.Slot, Slot, Environment, "eu", BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            specVersionRef: null, after: [drain.Key]);

    // Why: a drain kept changes nothing, so it asks no policy and nobody approves it. It waits, and ends once the slot is
    // empty; the slot stays drained.
    [TestMethod]
    public void ADrainThatKeepsTheSlot_HasNoGate_AndOnlyWaitsForTheSlotToEmpty()
    {
        // Given / When
        var drain = DrainWorkflow.For(Environment, new DrainStepGroup(Slot, " EU ", endsSlot: false), slotLevel: null, Requester);

        // Then
        Assert.AreEqual(WorkflowType.Drain, drain.Type);
        Assert.IsTrue(drain.KeepsSlot);
        Assert.IsNull(drain.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreEqual("drain-eu", drain.Drain.Key);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Empty], [.. drain.Drain.Steps.Select(step => step.Key)]);
        Assert.AreEqual(Slot, drain.Drain.Holds);
    }

    // Why: tearing a slot down destroys what its level built, so it is held to decommission policy and to the approvals it
    // asks for, and only after the slot is empty. The level's own policy step asks it of the destroy's plan, so nothing
    // stands before the drain, and the wait for the slot to empty starts at once.
    [TestMethod]
    public void ADrainThatTearsTheSlotDown_DestroysItsLevelAfterTheDrain_AskingDecommissionPolicyOfTheDestroy()
    {
        // Given
        var group = new DrainStepGroup(Slot, "eu", endsSlot: false);

        // When
        var drain = DrainWorkflow.For(Environment, group, SlotLevel(group), Requester);

        // Then
        var level = drain.InstanceStepGroups.Single();
        Assert.IsFalse(drain.KeepsSlot);
        Assert.IsNull(drain.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.DecommissionTime],
            drain.PolicyCheckpointsOf(level.Key, InstanceWorkflow.Keys.Policy));
        Assert.IsEmpty(drain.PolicyCheckpointsOf(drain.Drain.Key, InstanceWorkflow.Keys.Empty));
        Assert.AreSequenceEqual(["drain-eu"], [.. level.DependsOn]);
        Assert.IsEmpty(drain.Drain.DependsOn);
        Assert.AreEqual("Tear down slot eu", level.Label);
    }

    // Why: a slot with no level of its own has nothing to destroy; it ends once it is empty, and the drain is what ends it.
    // A slot with a level is ended by that level's teardown, so the drain must not end it too.
    [TestMethod]
    public void ADrainEndsTheSlotItself_OnlyWhereTheSlotHasNoLevel()
    {
        var ends = new DrainStepGroup(Slot, "eu", endsSlot: true);

        Assert.AreSequenceEqual(
            [InstanceWorkflow.Keys.Empty, InstanceWorkflow.Keys.Decommission], [.. ends.Steps.Select(step => step.Key)]);
        Assert.IsFalse(DrainWorkflow.For(Environment, ends, slotLevel: null, Requester).KeepsSlot);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => DrainWorkflow.For(Environment, ends, SlotLevel(ends), Requester));
    }

    // Why: the drain holds the slot from when it is reached, so no other work acts there while it waits, and the event
    // says it is a drain, so nothing starts a tool's plan half for it.
    [TestMethod]
    public void AReachedDrain_HoldsItsSlot_AndSaysItIsADrain()
    {
        // Given
        var drain = DrainWorkflow.For(Environment, new DrainStepGroup(Slot, "eu", endsSlot: false), slotLevel: null, Requester);

        // When
        var execution = new GroupExecution(drain, drain.LatestAttempt!, drain.Drain, Requester);

        // Then
        Assert.IsTrue(execution.HoldsInstance);
        Assert.AreEqual(Slot.Id, execution.InstanceId);
        Assert.AreEqual(StepGroupType.Drain, execution.GroupType);
        Assert.AreEqual(
            nameof(StepGroupType.Drain), execution.DomainEvents!.OfType<GroupExecutionReachedDomainEvent>().Single().GroupType);
    }
}
