using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// SlotInstance is the environment layer's phase-4 record: one per (environment × slot
/// name), holding what that slot should be realised from and what is actually there.
/// <para>
/// It gives the environment layer the same two things the workload layer already had — <b>out of date,
/// meaning Desired ≠ Observed</b>, and a physical binding established once rather than re-derived.
/// Both were missing before, which is why editing a governance rule could relocate running work.
/// </para>
/// </summary>
[TestClass]
public class SlotInstanceTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private static EntityRef EnvironmentRef() =>
        EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static EntityRef Target(string suffix = "a") =>
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, DeterministicId(0x40, suffix));

    private static EnvironmentTarget Dns(EntityRef target) => new(target, ExecutionTargetType.AwsAccount, "dns");

    private static EntityRef EnvironmentVersion(string suffix = "a") =>
        EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, DeterministicId(0x10, suffix));

    private static EntityRef Blueprint(string suffix = "a") =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, DeterministicId(0x20, suffix));

    /// <summary>
    /// Stable ids per (prefix, suffix) so a test can name "the same version" twice without threading
    /// a variable through every helper.
    /// </summary>
    private static Guid DeterministicId(byte prefix, string suffix)
    {
        var bytes = new byte[16];
        bytes[0] = prefix;
        bytes[1] = (byte)suffix[0];
        return new Guid(bytes);
    }

    private static EnvironmentDesiredState Desired(
        string environmentVersion = "a",
        string blueprint = "a",
        string? parameters = """{"nodeCount":3}""",
        string? signature = "slot-a") =>
        new(
            EnvironmentVersion(environmentVersion),
            signature,
            Blueprint(blueprint),
            parameters);

    private static SlotInstance Instance(
        EnvironmentDesiredState? desired = null,
        string slotName = "de") =>
        new(EnvironmentRef(), slotName, desired ?? Desired(), OwnerId, null);

    private static EnvironmentObservedState Matching(
        EnvironmentDesiredState desired,
        HealthStatus health = HealthStatus.Healthy) =>
        new(desired.EnvironmentVersionRef, desired.Signature,
            desired.BlueprintVersionRef, desired.InputsJson, health, "reconciler");

    /// <summary>Brings an instance to Live, which is the state most behaviour is only meaningful in.</summary>
    private static SlotInstance LiveInstance(EnvironmentDesiredState desired)
    {
        var instance = Instance(desired);
        instance.RecordObservedState(Matching(desired), DateTimeOffset.UtcNow, null);
        return instance;
    }

    // ── Construction ──

    [TestMethod]
    public void Constructor_StartsPendingWithNothingObserved()
    {
        // Given / When
        var instance = Instance();

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.IsTrue(instance.Observed.IsAbsent);
        Assert.IsFalse(instance.IsLive);
    }

    // Why: the slot name is the key across versions, so it has to be stored the same way however
    // it was typed — otherwise "DE" and "de" would be two instances competing for one slot.
    [TestMethod]
    public void Constructor_NormalisesTheSlotName()
    {
        // Given / When
        var instance = Instance(slotName: "  DE  ");

        // Then
        Assert.AreEqual("de", instance.SlotName);
    }

    [TestMethod]
    public void Constructor_WithANonEnvironmentReference_Throws()
    {
        // Given / When
        var construct = () => new SlotInstance(
            EntityRef.To("component", Guid.CreateVersion7()), "de", Desired(), OwnerId, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Out of date ──

    // Why: <b>the question this aggregate exists to answer.</b> Recording only current state answers
    // "what is running" and leaves "is that what we asked for" unanswerable, and the second is the
    // one a reconciler acts on.
    [TestMethod]
    public void IsOutOfDate_WhenObservedMatchesDesired_IsFalse()
    {
        // Given
        var desired = Desired();

        // When
        var instance = LiveInstance(desired);

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: republishing an environment version that changes what gets built is precisely the act that
    // should make the slot out of date — a reconciler decides when to act on it, rather than the change propagating
    // the next time something unrelated happens to deploy.
    [TestMethod]
    public void SetDesiredState_WithAVersionThatBuildsSomethingElse_IsOutOfDate()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.ClearDomainEvents();

        // When
        instance.SetDesiredState(
            Desired(environmentVersion: "b", signature: "slot-b"), null);

        // Then
        Assert.IsTrue(instance.IsOutOfDate);
        Assert.IsNotEmpty(instance.DomainEvents!.OfType<EnvironmentInstanceOutOfDateDomainEvent>());
    }

    // Why: the defect a per-slot comparison fixes. An environment version is a manifest of every slot, so a
    // republish that changed another slot — or a declaration nothing builds — used to put this one out
    // of date too. The version moves; what this slot is built from does not; it is not out of date.
    [TestMethod]
    public void SetDesiredState_WithANewVersionThatBuildsTheSameThing_IsNotOutOfDate()
    {
        // Given
        var instance = LiveInstance(Desired());

        // When
        instance.SetDesiredState(Desired(environmentVersion: "b"), null);

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: a slot with no substrate of its own has nothing at the slot level to be out of date — its foundation is
    // judged on its own instance — so a slot standing on it must not read as out of date for ever.
    [TestMethod]
    public void ASlotThatBuildsNothingOfItsOwn_IsNotOutOfDate_OnceItStands()
    {
        // Given
        var desired = Desired(signature: null);
        var instance = Instance(desired);

        // When
        instance.RecordObservedState(
            new EnvironmentObservedState(
                desired.EnvironmentVersionRef, null, desired.BlueprintVersionRef, desired.InputsJson,
                HealthStatus.Healthy, "reconciler"),
            DateTimeOffset.UtcNow, null);

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: a Pending instance has nothing to be behind. Reporting it out of date before anything is
    // realised would send a reconciler to converge something that does not exist yet.
    [TestMethod]
    public void IsOutOfDate_WhilePending_IsFalse()
    {
        // Given / When
        var instance = Instance();

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: health is a separate axis. An environment running exactly the right substrate while
    // unhealthy has an operational problem, not a convergence problem, and answering it as out of date
    // would send a reconciler to re-run something already correct.
    [TestMethod]
    public void IsOutOfDate_ExcludesHealth()
    {
        // Given
        var desired = Desired();
        var instance = Instance(desired);

        // When
        instance.RecordObservedState(
            Matching(desired, HealthStatus.Unhealthy), DateTimeOffset.UtcNow, null);

        // Then
        Assert.AreEqual(HealthStatus.Unhealthy, instance.Observed.Health);
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: resolution re-runs often and mostly reaches the same answer. Announcing convergence work
    // that does not exist would have a reconciler chasing every no-op.
    [TestMethod]
    public void SetDesiredState_WithAnUnchangedState_IsANoOp()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.ClearDomainEvents();

        // When
        instance.SetDesiredState(Desired(), null);

        // Then
        Assert.IsEmpty(instance.DomainEvents!
            .OfType<EnvironmentInstanceDesiredStateChangedDomainEvent>());
    }

    // Why: catching up is as much a fact as falling behind — a dashboard that only ever learns about the second
    // shows every environment that was ever wrong as still wrong.
    [TestMethod]
    public void RecordObservedState_WhenTheSubstrateCatchesUp_IsUpToDateAgain()
    {
        // Given
        var next = Desired(environmentVersion: "b", signature: "slot-b");
        var instance = LiveInstance(Desired());
        instance.SetDesiredState(next, null);
        Assert.IsTrue(instance.IsOutOfDate);
        instance.ClearDomainEvents();

        // When
        instance.RecordObservedState(Matching(next), DateTimeOffset.UtcNow.AddMinutes(5), null);

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
        Assert.IsNotEmpty(instance.DomainEvents!.OfType<EnvironmentInstanceUpToDateDomainEvent>());
    }

    // Why: reports arrive out of order, and a stale one overwriting a newer reading would make an
    // environment flip between up to date and out of date according to network timing.
    [TestMethod]
    public void RecordObservedState_WithAnOlderObservation_IsIgnored()
    {
        // Given
        var desired = Desired();
        var instance = Instance(desired);
        var recent = DateTimeOffset.UtcNow;
        instance.RecordObservedState(Matching(desired), recent, null);

        // When — a late report from a reconciler that saw an older shape
        instance.RecordObservedState(
            new EnvironmentObservedState(
                EnvironmentVersion("z"), "slot-z", Blueprint("z"), null,
                HealthStatus.Unhealthy, "late-reconciler"),
            recent.AddMinutes(-5), null);

        // Then
        Assert.AreEqual(recent, instance.ObservedAt);
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // ── Binding ──

    // Why: the binding is established once, at realisation, which is what makes it deterministic,
    // auditable and drainable. Before it, nothing has been decided about where this slot runs.
    [TestMethod]
    public void BindTargets_RecordsEachTargetAndWhen()
    {
        // Given
        var instance = Instance();

        // When
        instance.BindTargets([Hosting.Entry(Target()), Dns(Target("dns"))], null);

        // Then
        Assert.IsTrue(instance.IsBoundTo(Target()));
        Assert.IsNotNull(instance.TargetBoundAt);
        Assert.HasCount(2, instance.Targets);
        Assert.AreSequenceEqual(
            ["aws", "aws.dns"],
            [.. instance.DomainEvents!.OfType<EnvironmentInstanceTargetBoundDomainEvent>().Select(bound => bound.Key)]);
    }

    // Why: <b>the defect this whole redesign exists to remove.</b> Relocating a live environment is a
    // transition — drain the old target, realise onto the new one — and letting a re-resolution
    // overwrite the binding would make it look as though work had moved when nothing had.
    [TestMethod]
    public void BindTargets_WhenItsAccountIsBoundElsewhere_IsRefused()
    {
        // Given
        var instance = Instance();
        instance.BindTargets(Hosting.On(Target("a")), null);

        // When
        var rebind = () => instance.BindTargets(Hosting.On(Target("b")), null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(rebind);
        Assert.Contains("not a re-resolution", error.Message);
        Assert.IsTrue(instance.IsBoundTo(Target("a")));
        Assert.IsFalse(instance.IsBoundTo(Target("b")));
    }

    // Why: the same for every key — what was built through aws.dns lives in the account it was bound to.
    [TestMethod]
    public void BindTargets_WhenAnotherKeyIsBoundElsewhere_IsRefused_NamingIt()
    {
        // Given
        var instance = Instance();
        instance.BindTargets([Hosting.Entry(Target()), Dns(Target("dns"))], null);

        // When
        var rebind = () => instance.BindTargets([Hosting.Entry(Target()), Dns(Target("elsewhere"))], null);

        // Then
        Assert.Contains("aws.dns", Assert.ThrowsExactly<OrchestratorDomainException>(rebind).Message);
        Assert.AreEqual(Target("dns"), instance.Targets.Single(bound => bound.Alias == "dns").TargetRef);
    }

    // Why: a key the version names later is bound when the slot is next built, beside what is bound already.
    [TestMethod]
    public void BindTargets_AKeyNamedLater_IsBoundBesideTheOthers()
    {
        // Given
        var instance = Instance();
        instance.BindTargets(Hosting.On(Target()), null);
        instance.ClearDomainEvents();

        // When
        instance.BindTargets([Hosting.Entry(Target()), Dns(Target("dns"))], null);

        // Then
        Assert.HasCount(2, instance.Targets);
        Assert.AreEqual("aws.dns", instance.DomainEvents!.OfType<EnvironmentInstanceTargetBoundDomainEvent>().Single().Key);
    }

    // Why: a retried realisation reaching the same answer must not fail. Idempotence is what lets
    // the caller retry without first checking.
    [TestMethod]
    public void BindTargets_WithTheSameTargets_IsIdempotent()
    {
        // Given
        var instance = Instance();
        instance.BindTargets(Hosting.On(Target()), null);
        instance.ClearDomainEvents();

        // When
        instance.BindTargets(Hosting.On(Target()), null);

        // Then
        Assert.IsEmpty(instance.DomainEvents!.OfType<EnvironmentInstanceTargetBoundDomainEvent>());
    }

    // Why: no key is special, so a slot reaching only an aliased account binds it like any other — and one reaching
    // nothing has no binding to make.
    [TestMethod]
    public void BindTargets_BindsAnyKey_AndRefusesNothingToBind()
    {
        // Given
        var instance = Instance();

        // When
        instance.BindTargets([Dns(Target())], null);
        var nothing = () => Instance().BindTargets([], null);

        // Then
        Assert.IsTrue(instance.IsBoundTo(Target()));
        Assert.ThrowsExactly<OrchestratorDomainException>(nothing);
    }

    // ── Realisation outputs ──

    // Why: a run reports everything it made rather than a delta. Merging would leave an output from
    // a previous shape of the environment standing after the thing that produced it was removed —
    // a blueprint would then read a subnet id for a subnet that no longer exists.
    [TestMethod]
    public void RecordRealizationOutputs_ReplacesWholesaleRatherThanMerging()
    {
        // Given
        var instance = Instance();
        instance.RecordRealizationOutputs(
            [
                new EnvironmentOutput("vpcId", "\"vpc-1\""),
                new EnvironmentOutput("subnetIds", """["subnet-a","subnet-b"]""")
            ], null);

        // When — a later run that no longer makes subnets
        instance.RecordRealizationOutputs([new EnvironmentOutput("vpcId", "\"vpc-2\"")], null);

        // Then
        Assert.HasCount(1, instance.RealizationOutputs);
        Assert.AreEqual("\"vpc-2\"", instance.FindRealizationOutput("vpcId")!.Json);
        Assert.IsNull(instance.FindRealizationOutput("subnetIds"));
    }

    [TestMethod]
    public void RecordRealizationOutputs_ReportingOneNameTwice_IsRefused()
    {
        // Given
        var instance = Instance();

        // When
        var record = () => instance.RecordRealizationOutputs(
            [
                new EnvironmentOutput("vpcId", "\"vpc-1\""),
                new EnvironmentOutput("vpcId", "\"vpc-2\"")
            ], null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(record);
        Assert.Contains("A name has one value", error.Message);
    }

    // Why: a re-run producing what it produced last time is not news, and an event per reconcile
    // would drown the ones that mean something.
    [TestMethod]
    public void RecordRealizationOutputs_WithAnUnchangedSet_IsANoOp()
    {
        // Given
        var instance = Instance();
        instance.RecordRealizationOutputs([new EnvironmentOutput("vpcId", "\"vpc-1\"")], null);
        instance.ClearDomainEvents();

        // When
        instance.RecordRealizationOutputs([new EnvironmentOutput("vpcId", "\"vpc-1\"")], null);

        // Then
        Assert.IsEmpty(instance.DomainEvents!
            .OfType<EnvironmentInstanceRealizationOutputsRecordedDomainEvent>());
    }

    // ── Lifecycle ──

    // Why: the first non-absent observation is what turns a realisation request into a running
    // environment. Nothing else can tell, because only the execution plane knows it is there.
    [TestMethod]
    public void RecordObservedState_WhenPendingAndSomethingIsThere_BecomesLive()
    {
        // Given
        var desired = Desired();
        var instance = Instance(desired);

        // When
        instance.RecordObservedState(Matching(desired), DateTimeOffset.UtcNow, null);

        // Then
        Assert.AreEqual(InstanceLifecycle.Live, instance.Lifecycle);
        Assert.IsTrue(instance.IsLive);
        Assert.IsNotEmpty(instance.DomainEvents!.OfType<EnvironmentInstanceBecameLiveDomainEvent>());
    }

    // Why: whether work may land here is the slot's state, not its lifecycle. Draining used to be a lifecycle here,
    // which made "we are moving work off eu-west" and "eu-west's substrate is being torn down" one field.
    [TestMethod]
    public void Lifecycle_HasNoDrainingState()
    {
        Assert.IsFalse(Enum.GetNames<InstanceLifecycle>().Contains("Draining"));
    }

    // Why: a drain means what stands there has to leave. A cordon on top would let it stay, so once a slot drains the
    // way back is to make it schedulable again, never to cordon it.
    [TestMethod]
    public void Cordon_OnADrainingSlot_IsRefused()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.Drain(until: null, reason: null, null);

        // When
        var cordon = () => instance.Cordon("Hold it here.", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(cordon);
        Assert.AreEqual(SlotStatus.Draining, instance.State);
    }

    [TestMethod]
    public void Lifecycle_WalksFromPendingToTerminated()
    {
        // Given
        var instance = LiveInstance(Desired());

        // When
        instance.StartTerminating(null);
        instance.CompleteTermination(null);

        // Then
        Assert.AreEqual(InstanceLifecycle.TornDown, instance.Lifecycle);
        Assert.IsTrue(instance.Observed.IsAbsent);
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: a slot kept "draining" after its teardown read as a decision still in force, and the Recreate sheet said it
    // would come back schedulable as if that were news. Nothing lands on a slot that is gone, so its drain goes with it.
    [TestMethod]
    public void CompleteTermination_OfADrainingSlot_ClearsTheDrain()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.Drain(DateTimeOffset.UtcNow.AddDays(1), "Moving to italynorth.", null);
        instance.StartTerminating(null);

        // When
        instance.CompleteTermination(null);

        // Then
        Assert.AreEqual(SlotStatus.Schedulable, instance.State);
        Assert.IsNull(instance.DrainingUntil);
        Assert.IsNull(instance.StateReason);
        Assert.IsNotNull(instance.StateChangedAt);
    }

    // Why: what was healthy was torn down. A recreated slot that kept it read as healthy four hours ago
    // before anything had been built for it.
    [TestMethod]
    public void Reinstate_ForgetsTheHealthOfWhatWasTornDown()
    {
        // Given
        var instance = LiveInstance(Desired());
        Assert.IsNotNull(instance.LastHealthyAt);
        instance.StartTerminating(null);
        instance.CompleteTermination(null);

        // When
        instance.Reinstate(Desired(), Hosting.On(Target()), null);

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.IsNull(instance.LastHealthyAt);
    }

    // Why: completing a termination that never started would mark an environment gone while its
    // substrate was still running — the most misleading state this aggregate could hold.
    [TestMethod]
    public void CompleteTermination_WithoutTerminating_Throws()
    {
        // Given
        var instance = LiveInstance(Desired());

        // When
        var complete = () => instance.CompleteTermination(null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(complete);
    }

    // Why: giving a torn-down instance a new desired state would queue convergence work against
    // something nobody intends to bring back.
    [TestMethod]
    public void SetDesiredState_OnATerminatingInstance_Throws()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.StartTerminating(null);

        // When
        var set = () => instance.SetDesiredState(Desired(environmentVersion: "b"), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
    }

    // ── Scheduling ──

    // Why: cordoning a slot during an incident is one act on the slot, said with why. It builds nothing, so all it
    // changes is the state, and the audit log says who did it and why.
    [TestMethod]
    public void Cordon_StopsNewWork_AndSaysWhy()
    {
        // Given
        var instance = LiveInstance(Desired());

        // When
        instance.Cordon("  Paging storm in eu-west.  ", null);

        // Then
        Assert.AreEqual(SlotStatus.Cordoned, instance.State);
        Assert.IsFalse(instance.IsSchedulable);
        Assert.AreEqual("Paging storm in eu-west.", instance.StateReason);
        Assert.IsNotNull(instance.StateChangedAt);
        var changed = instance.DomainEvents!.OfType<EnvironmentInstanceSlotStateChangedDomainEvent>().Single();
        Assert.AreEqual("Schedulable", changed.PreviousState);
        Assert.AreEqual("Cordoned", changed.State);
        Assert.AreEqual("Paging storm in eu-west.", changed.Reason);
    }

    // Why: asking again for what already holds is what a retry or a second click does. It must not add an audit entry
    // that reads as a second decision.
    [TestMethod]
    public void Cordon_WhenAlreadyCordonedForTheSameReason_ChangesNothing()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.Cordon("Incident.", null);
        instance.ClearDomainEvents();
        var token = instance.ConcurrencyToken;

        // When
        instance.Cordon("Incident.", null);

        // Then
        Assert.IsEmpty(instance.DomainEvents ?? []);
        Assert.AreEqual(token, instance.ConcurrencyToken);
    }

    // Why: a drain's deadline is the owners' notice. Draining again moves it, and only a drain carries one.
    [TestMethod]
    public void Drain_SetsAndMovesTheDeadline_AndUncordonClearsIt()
    {
        // Given
        var instance = LiveInstance(Desired());
        var first = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var later = first.AddDays(14);

        // When
        instance.Drain(first, null, null);
        instance.Drain(later, null, null);

        // Then
        Assert.AreEqual(SlotStatus.Draining, instance.State);
        Assert.AreEqual(later, instance.DrainingUntil);

        instance.Uncordon(null);
        Assert.AreEqual(SlotStatus.Schedulable, instance.State);
        Assert.IsNull(instance.DrainingUntil);
        Assert.IsNull(instance.StateReason);
    }

    // Why: a slot going away, or gone, takes nothing whatever it is marked. Marking it would read as a decision that
    // still mattered.
    [TestMethod]
    public void Cordon_OnASlotBeingTornDown_IsRefused()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.StartTerminating(null);

        // When
        var cordon = () => instance.Cordon(null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(cordon);
    }

    // Why: asking a torn-down slot to stand again is asking it to take work, whatever it was marked while it went.
    [TestMethod]
    public void Reinstate_ComesBackSchedulable()
    {
        // Given
        var instance = LiveInstance(Desired());
        instance.Drain(null, "Moving to eu-north.", null);
        instance.StartTerminating(null);
        instance.CompleteTermination(null);

        // When
        instance.Reinstate(Desired(), Hosting.On(Target()), null);

        // Then
        Assert.AreEqual(SlotStatus.Schedulable, instance.State);
        Assert.IsNull(instance.StateReason);
    }

    // ── Standing ──

    // Why: a slot found with nothing of its own level — its plan rejected — would otherwise read as somewhere to deploy,
    // and let work land on a cluster that was never built.
    [TestMethod]
    public void ASlotObservedWithoutItsLevel_IsLive_ButNotStanding()
    {
        // Given
        var desired = Desired();
        var instance = Instance(desired);

        // When
        instance.RecordObservedState(Matching(desired), DateTimeOffset.UtcNow, null);
        var landingZoneOnly = Instance(desired);
        landingZoneOnly.RecordObservedState(
            new EnvironmentObservedState(desired.EnvironmentVersionRef, null,
                desired.BlueprintVersionRef, desired.InputsJson, HealthStatus.Healthy, "reconciler"),
            DateTimeOffset.UtcNow,
            null);

        // Then
        Assert.IsTrue(instance.IsStanding);
        Assert.IsTrue(landingZoneOnly.IsLive);
        Assert.IsFalse(landingZoneOnly.IsStanding);
    }

    // Why: a slot built once and asked for a newer version stands on what it has — that is out of date, not absence, and
    // what already runs there must keep taking rollouts.
    [TestMethod]
    public void ASlotBuiltOnce_StillStands_WhenAskedForANewerVersion()
    {
        // Given
        var instance = LiveInstance(Desired());

        // When
        instance.SetDesiredState(Desired(environmentVersion: "b", signature: "slot-b"), null);

        // Then
        Assert.IsTrue(instance.IsOutOfDate);
        Assert.IsTrue(instance.IsStanding);
    }
}
