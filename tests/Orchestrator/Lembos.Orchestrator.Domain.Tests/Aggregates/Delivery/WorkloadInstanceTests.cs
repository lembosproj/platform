using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// WorkloadInstance is where the versioning model pays off: one record per building block per slot, holding both what
/// should be running and what is. <b>Drift — Desired ≠ Observed — is the question it exists to answer.</b>
/// Recording only current state answers "what is running" and leaves "is that what we asked for" unanswerable,
/// and the second question is the one a reconciler acts on.
/// </summary>
[TestClass]
public class WorkloadInstanceTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly Guid EnvironmentInstanceId = Guid.CreateVersion7();

    private static EntityRef Blueprint(string suffix = "a") =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, DeterministicId(0x10, suffix));

    private static EntityRef Artifact(string suffix = "a") =>
        EntityRef.To(InfrastructureEntityTypes.Artifact, DeterministicId(0x20, suffix));

    /// <summary>
    /// Stable ids per (prefix, suffix) so a test can name "the same artifact" twice without threading a
    /// variable through every helper.
    /// </summary>
    private static Guid DeterministicId(byte prefix, string suffix)
    {
        var bytes = new byte[16];
        bytes[0] = prefix;
        bytes[1] = (byte)suffix[0];
        return new Guid(bytes);
    }

    private static DesiredState ComponentDesired(
        string blueprint = "a",
        string artifact = "a",
        string? parameters = """{"replicas":2}""") =>
        new(
            Blueprint(blueprint),
            Artifact(artifact),
            EntityRef.To("instance-spec-version", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            parameters);

    private static WorkloadInstance ComponentWorkloadInstance(DesiredState? desired = null) =>
        WorkloadInstance.For(
            InstanceType.Component,
            EntityRef.To("component", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()),
            EnvironmentInstanceId,
            "de",
            desired ?? ComponentDesired(),
            OwnerId,
            null);

    private static ObservedState MatchingObservation(DesiredState desired, HealthStatus health = HealthStatus.Healthy) =>
        new(desired.BlueprintVersionRef, desired.ArtifactRef, desired.InputsJson, health, "execution-agent");

    // ── Provenance ──

    // Why: DesiredState's equality is the drift comparison and deliberately ignores the spec and
    // environment version refs. Guarded on it, SetDesiredState silently refused any change that was
    // only provenance — which is exactly the change that answers "which declaration produced this",
    // so the ref stayed null however faithfully a caller supplied it.
    [TestMethod]
    public void SettingOnlyTheProvenance_IsStoredRatherThanTreatedAsNoChange()
    {
        // Given — an instance whose desired state records no declaration behind it.
        var instance = ComponentWorkloadInstance(new DesiredState(
            Blueprint("a"), Artifact("a"), null, null, """{"replicas":2}"""));

        Assert.IsNull(instance.Desired.InstanceSpecVersionRef);

        // When — every pin identical, only the declaration behind them recorded.
        var withProvenance = new DesiredState(
            instance.Desired.BlueprintVersionRef,
            instance.Desired.ArtifactRef,
            EntityRef.To("instance-spec-version", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            instance.Desired.InputsJson);

        // The two are equal by the drift comparison, which is the whole trap.
        Assert.AreEqual(instance.Desired, withProvenance);

        instance.SetDesiredState(withProvenance, null);

        // Then
        Assert.IsNotNull(instance.Desired.InstanceSpecVersionRef);
        Assert.IsNotNull(instance.Desired.EnvironmentVersionRef);
    }

    // Why: the guard still has to work for what it was written for. Re-setting an identical state must
    // stay silent, or every reconcile would read as a decision somebody took.
    [TestMethod]
    public void ReapplyingAnIdenticalDesiredState_AnnouncesNothing()
    {
        var instance = ComponentWorkloadInstance();
        instance.ClearDomainEvents();

        instance.SetDesiredState(instance.Desired, null);

        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDesiredStateChangedDomainEvent>());
    }

    // ── Construction ──

    [TestMethod]
    public void Constructor_StartsPendingWithNothingObserved()
    {
        // Given / When
        var instance = ComponentWorkloadInstance();

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.IsTrue(instance.AwaitingFirstObservation);
        Assert.IsFalse(instance.HasDrifted);
    }

    // Why: a caller holding a type gets that type's own instance, whose rules are its own; a slot is a level of the
    // environment, never a workload placed in one, and making one through here would give it a subject it cannot have.
    [TestMethod]
    public void For_MakesEachWorkloadTypesOwnInstance_AndRefusesASlot()
    {
        // Given
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var desired = new DesiredState(Blueprint(), null, null, null, null);

        // When
        var component = WorkloadInstance.For(
            InstanceType.Component, EntityRef.To("component", Guid.CreateVersion7()), environment, EnvironmentInstanceId, "de", desired, OwnerId, null);
        var resource = WorkloadInstance.For(
            InstanceType.Resource, EntityRef.To("resource", Guid.CreateVersion7()), environment, EnvironmentInstanceId, "de", desired, OwnerId, null);

        // Then
        Assert.IsInstanceOfType<ComponentInstance>(component);
        Assert.IsInstanceOfType<ResourceInstance>(resource);
        Assert.AreEqual(InstanceType.Resource, resource.Type);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => WorkloadInstance.For(
            InstanceType.Slot, EntityRef.To("component", Guid.CreateVersion7()), environment, EnvironmentInstanceId, "de", desired, OwnerId, null));
    }

    // Why: a placement is made by the rollout that first deploys into it (ADR015), before any build is recorded on it
    // — the rollout records the one it ships. Refusing it would make the first rollout into a slot impossible.
    [TestMethod]
    public void Constructor_ForComponentWithoutArtifact_IsAccepted()
    {
        // Given
        var noArtifact = new DesiredState(Blueprint(), null, null, null, null);

        // When
        var instance = WorkloadInstance.For(
            InstanceType.Component, EntityRef.To("component", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), EnvironmentInstanceId, "de", noArtifact, OwnerId, null);

        // Then
        Assert.IsNull(instance.Desired.ArtifactRef);
    }

    // Why: a database is provisioned from a blueprint, not built from source. An artifact on a resource
    // instance is a category error nothing downstream could interpret.
    [TestMethod]
    public void Constructor_ForResourceWithAnArtifact_Throws()
    {
        // Given / When
        var construct = () => WorkloadInstance.For(
            InstanceType.Resource, EntityRef.To("resource", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), EnvironmentInstanceId, "de",
            ComponentDesired(), OwnerId, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_ForResourceWithoutAnArtifact_IsAccepted()
    {
        // Given
        var resourceDesired = new DesiredState(Blueprint(), null, null, null, null);

        // When
        var instance = WorkloadInstance.For(
            InstanceType.Resource, EntityRef.To("resource", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), EnvironmentInstanceId, "de",
            resourceDesired, OwnerId, null);

        // Then
        Assert.AreEqual(InstanceType.Resource, instance.Type);
    }

    [TestMethod]
    public void Constructor_WithMismatchedSubjectType_Throws()
    {
        // Given / When
        var construct = () => WorkloadInstance.For(
            InstanceType.Component, EntityRef.To("resource", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), EnvironmentInstanceId, "de",
            ComponentDesired(), OwnerId, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Drift: the core behaviour ──

    // Why: a instance running exactly what was asked for is the healthy baseline. If this reported drift,
    // every reconciler would loop forever.
    [TestMethod]
    public void HasDrifted_WhenObservationMatchesDesired_IsFalse()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);

        // When
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow);

        // Then
        Assert.AreEqual(InstanceLifecycle.Live, instance.Lifecycle);
        Assert.IsFalse(instance.HasDrifted);
    }

    // Why: <b>the case the whole aggregate exists for.</b> Publishing a config version and pinning it
    // changes desired state without anything being deployed, so the change shows up as work still to do — out of date,
    // not drift: what stands is what Lembos applied (ADR005). Without this comparison it would instead take effect
    // silently on the next unrelated deployment.
    [TestMethod]
    public void IsOutOfDate_AfterDesiredChangesWithNoNewObservation_AndItHasNotDrifted()
    {
        // Given
        var original = ComponentDesired();
        var instance = ComponentWorkloadInstance(original);
        instance.RecordObservedState(MatchingObservation(original), DateTimeOffset.UtcNow);
        Assert.IsFalse(instance.IsOutOfDate);
        instance.ClearDomainEvents();

        // When — new values are asked for
        instance.SetDesiredState(original.WithInputs("""{"replicas":4}"""), null);

        // Then
        Assert.IsTrue(instance.IsOutOfDate);
        Assert.IsFalse(instance.HasDrifted);
        Assert.HasCount(1, instance.DomainEvents!.OfType<WorkloadInstanceDesiredStateChangedDomainEvent>());
    }

    // Why: what runs not being what is asked for is work still to do, not drift: drift is what a drift check finds
    // changed outside Lembos (ADR005). Raised as drift, every release under way would read as a hand edit.
    [TestMethod]
    public void RecordObservedState_WhenObservationDivergesFromDesired_IsOutOfDate_AndRaisesNoDrift()
    {
        // Given
        var desired = ComponentDesired(artifact: "a");
        var instance = ComponentWorkloadInstance(desired);
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow);
        instance.ClearDomainEvents();

        // When — something else is actually running
        var divergent = new ObservedState(
            desired.BlueprintVersionRef, Artifact("z"),
            desired.InputsJson, HealthStatus.Healthy, "execution-agent");
        instance.RecordObservedState(divergent, DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsTrue(instance.IsOutOfDate);
        Assert.IsFalse(instance.HasDrifted);
        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDriftDetectedDomainEvent>());
    }

    // Why: an instance can stay out of date for days, a release held for approval. Every observation meanwhile must
    // not announce drift, or the bus would carry a hand edit that never happened for as long as it waited.
    [TestMethod]
    public void RecordObservedState_WhileOutOfDate_RaisesNoDriftEvent()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        var divergent = new ObservedState(
            desired.BlueprintVersionRef, Artifact("z"),
            desired.InputsJson, HealthStatus.Healthy, "agent");
        instance.RecordObservedState(divergent, DateTimeOffset.UtcNow);
        Assert.IsTrue(instance.IsOutOfDate);
        instance.ClearDomainEvents();

        // When
        instance.RecordObservedState(divergent, DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDriftDetectedDomainEvent>());
        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDriftResolvedDomainEvent>());
    }

    // Why: an observation that catches up with what is asked for is the work done. Said as drift resolved, it would
    // read as a hand edit put right that nobody made.
    [TestMethod]
    public void RecordObservedState_WhenTheObservationCatchesUp_IsUpToDate_AndRaisesNoDrift()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef,
                Artifact("z"), desired.InputsJson, HealthStatus.Healthy, "agent"),
            DateTimeOffset.UtcNow);
        instance.ClearDomainEvents();

        // When
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDriftResolvedDomainEvent>());
    }

    // Why: the values are part of desired state, so one that runs otherwise is out of date — a case a
    // version-only comparison would miss entirely. Any of them, not a chosen few: an instance whose
    // size class was changed by hand has diverged from intent exactly as much as one that was rescaled.
    [TestMethod]
    [DataRow("""{"replicas":1}""", "a replica count changed by hand")]
    [DataRow("""{"replicas":3,"sizeClass":"large"}""", "a size class changed by hand")]
    [DataRow("""{"replicas":3,"ingress":{"host":"elsewhere"}}""", "an ingress host changed by hand")]
    public void IsOutOfDate_WhenAnyResolvedValueDiffers_IsTrue(string observed, string because)
    {
        // Given
        var desired = ComponentDesired(parameters: """{"replicas":3,"sizeClass":"small"}""");
        var instance = ComponentWorkloadInstance(desired);

        // When
        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef,
                desired.ArtifactRef, observed, HealthStatus.Healthy, "agent"),
            DateTimeOffset.UtcNow);

        // Then
        Assert.IsTrue(instance.IsOutOfDate, because);
    }

    // Why: the comparison has to survive a serialiser changing its mind about key order, or every
    // observation would read out of date and a reconciler would redeploy correct instances forever.
    [TestMethod]
    public void IsOutOfDate_WhenTheSameValuesArriveInADifferentOrder_IsFalse()
    {
        // Given
        var desired = ComponentDesired(parameters: """{"replicas":3,"sizeClass":"small"}""");
        var instance = ComponentWorkloadInstance(desired);

        // When the same values are reported with their members the other way round
        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef,
                desired.ArtifactRef, """{ "sizeClass": "small", "replicas": 3 }""",
                HealthStatus.Healthy, "agent"),
            DateTimeOffset.UtcNow);

        // Then
        Assert.IsFalse(instance.IsOutOfDate);
    }

    // Why: an unhealthy instance running exactly the right versions is an application problem, not a
    // convergence problem. Reporting it as drift would send a reconciler to redeploy correct code.
    [TestMethod]
    public void HasDrifted_WhenVersionsMatchButHealthIsBad_IsFalse()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);

        // When
        instance.RecordObservedState(
            MatchingObservation(desired, HealthStatus.Unhealthy), DateTimeOffset.UtcNow);

        // Then
        Assert.IsFalse(instance.HasDrifted);
        Assert.IsFalse(instance.IsHealthy);
    }

    // Why: a Pending instance has not been acted on yet — it is not drifted. Conflating them would make
    // every newly created instance look like a reconciliation failure.
    [TestMethod]
    public void HasDrifted_WhilePending_IsFalse()
    {
        // Given
        var instance = ComponentWorkloadInstance();

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.IsFalse(instance.HasDrifted);
        Assert.IsTrue(instance.AwaitingFirstObservation);
    }

    // Why: provenance records *why* the pins are what they are. Two states pinning identical versions are not
    // in drift because the reasoning was recorded differently — republishing a spec that resolved to the same
    // blueprint must not look like a change.
    [TestMethod]
    public void DesiredState_Equality_IgnoresProvenanceReferences()
    {
        // Given
        var left = new DesiredState(
            Blueprint(), Artifact(),
            EntityRef.To("instance-spec-version", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()), """{"replicas":2}""");

        var right = new DesiredState(
            Blueprint(), Artifact(),
            EntityRef.To("instance-spec-version", Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()), """{"replicas":2}""");

        // Then
        Assert.AreEqual(left, right);
    }

    // ── Observation ordering ──

    // Why: out-of-order reports are normal with several reporters and retries. Accepting a stale one would
    // overwrite a newer reading and could invent drift that no longer exists.
    [TestMethod]
    public void RecordObservedState_WithAnOlderObservation_IsIgnored()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        var now = DateTimeOffset.UtcNow;
        instance.RecordObservedState(MatchingObservation(desired), now);

        // When — a delayed report from before the current one
        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef,
                Artifact("z"), null, HealthStatus.Unhealthy, "late-agent"),
            now.AddMinutes(-5));

        // Then
        Assert.IsFalse(instance.HasDrifted);
        Assert.IsTrue(instance.IsHealthy);
    }

    // ── Health ──

    // Why: health changes independently of deployment, which is the original reason workload instances had to be real
    // aggregates rather than a query over deployment history.
    [TestMethod]
    public void RecordHealthCheck_ChangesHealthWithoutTouchingVersionPins()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow);
        instance.ClearDomainEvents();

        // When
        instance.RecordHealthCheck(HealthStatus.Unhealthy, "probe", DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.AreEqual(HealthStatus.Unhealthy, instance.Observed.Health);
        Assert.AreEqual(desired.ArtifactRef, instance.Observed.ArtifactRef);
        Assert.IsFalse(instance.HasDrifted);

        var raised = instance.DomainEvents!.OfType<WorkloadInstanceHealthChangedDomainEvent>().Single();
    }

    // Why: probes run constantly and mostly report the same thing. An event per probe would be pure noise.
    [TestMethod]
    public void RecordHealthCheck_WithUnchangedHealth_RaisesNothing()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow);
        instance.ClearDomainEvents();

        // When
        instance.RecordHealthCheck(HealthStatus.Healthy, "probe", DateTimeOffset.UtcNow.AddMinutes(1));

        // Then
        Assert.IsEmpty(instance.DomainEvents ?? []);
    }

    [TestMethod]
    public void RecordHealthCheck_WhenHealthy_TracksLastHealthyAt()
    {
        // Given
        var instance = ComponentWorkloadInstance();
        var checkedAt = DateTimeOffset.UtcNow;

        // When
        instance.RecordHealthCheck(HealthStatus.Healthy, "probe", checkedAt);

        // Then
        Assert.AreEqual(checkedAt, instance.LastHealthyAt);
    }

    // ── Lifecycle ──

    [TestMethod]
    public void SetDesiredState_WhenTerminating_Throws()
    {
        // Given
        var instance = ComponentWorkloadInstance();
        instance.StartTerminating("environment torn down", null);

        // When
        var setDesired = () => instance.SetDesiredState(ComponentDesired(artifact: "z"), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(setDesired);
    }

    [TestMethod]
    public void CompleteTermination_ClearsObservedState()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        instance.RecordObservedState(MatchingObservation(desired), DateTimeOffset.UtcNow);
        instance.StartTerminating("no longer needed", null);

        // When
        instance.CompleteTermination(null);

        // Then
        Assert.AreEqual(InstanceLifecycle.Terminated, instance.Lifecycle);
        Assert.IsTrue(instance.Observed.IsAbsent);
        Assert.IsFalse(instance.HasDrifted);
    }

    // Why: a spec version that still names the slot asks for the placement again. Bringing back the same record keeps
    // its deployments as one line, before and after the teardown; one still standing or still going is not placed again.
    [TestMethod]
    public void Reinstate_PlacesATornDownPlacementAgain_AndNothingElse()
    {
        // Given
        var instance = ComponentWorkloadInstance();
        Assert.ThrowsExactly<OrchestratorDomainException>(() => instance.Reinstate(ComponentDesired(artifact: "z"), null));
        instance.StartTerminating("moved away", null);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => instance.Reinstate(ComponentDesired(artifact: "z"), null));
        instance.CompleteTermination(null);

        // When
        instance.Reinstate(ComponentDesired(artifact: "z"), null);

        // Then
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.AreEqual(ComponentDesired(artifact: "z"), instance.Desired);
        Assert.IsNotEmpty(instance.DomainEvents!.OfType<WorkloadInstanceReinstatedDomainEvent>());
    }

    // Why: re-recording the same desired state is what an idempotent planner produces on retry. Raising an
    // event would announce convergence work that does not exist.
    [TestMethod]
    public void SetDesiredState_WithTheSameState_RaisesNothing()
    {
        // Given
        var desired = ComponentDesired();
        var instance = ComponentWorkloadInstance(desired);
        instance.SetDesiredState(desired, null);
        instance.ClearDomainEvents();

        // When
        instance.SetDesiredState(desired, null);

        // Then
        Assert.IsEmpty(instance.DomainEvents ?? []);
    }
}
