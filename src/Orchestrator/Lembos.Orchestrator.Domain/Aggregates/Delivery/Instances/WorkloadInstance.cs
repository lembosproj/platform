using Lembos.Core;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// One workload in one slot of one environment: what it <i>should</i> be running (<see cref="Desired"/>) and what it
/// <i>is</i> running (<see cref="Observed"/>). It is a <see cref="ComponentInstance"/> or a
/// <see cref="ResourceInstance"/>.
/// </summary>
/// <remarks>
/// Out of date (<see cref="IsOutOfDate"/>) and drifted (<see cref="HasDrifted"/>) are two questions, kept apart
/// (ADR005).
/// </remarks>
public abstract class WorkloadInstance : Instance
{
    /// <summary>The Component or Resource placed here.</summary>
    public EntityRef SubjectRef { get; private set; } = null!;

    /// <summary>
    /// The slot instance this runs in. It carries the execution target, the slot's outputs and whether the slot accepts
    /// work, so where this instance runs is read through it and never worked out again.
    /// </summary>
    public Guid EnvironmentInstanceId { get; private set; }

    /// <summary>The slot, by the name that identifies it across environment versions.</summary>
    public string SlotName { get; private set; } = null!;

    public DesiredState Desired { get; private set; } = null!;
    public ObservedState Observed { get; private set; } = ObservedState.Nothing;

    // EF Core
    protected WorkloadInstance() { }

    protected WorkloadInstance(
        InstanceType type,
        string subjectType,
        EntityRef subjectRef,
        EntityRef environmentRef,
        Guid environmentInstanceId,
        string slotName,
        DesiredState desired,
        Guid ownerId,
        Guid? createdById)
        : base(type, environmentRef, ownerId, createdById)
    {
        if (subjectRef is null)
            throw new OrchestratorDomainException("An instance must reference what is placed.");
        if (environmentInstanceId == Guid.Empty)
            throw new OrchestratorDomainException(
                "An instance must name the slot instance it runs in — there would otherwise be nowhere for it to run.");
        if (string.IsNullOrWhiteSpace(slotName))
            throw new OrchestratorDomainException("An instance must name a slot.");
        if (desired is null)
            throw new OrchestratorDomainException("An instance must have a desired state.");
        if (subjectRef.Type != subjectType)
            throw new OrchestratorDomainException($"{Article.CapitalBefore(type)} instance must reference a '{subjectType}', not '{subjectRef.Type}'.");

        ValidateDesired(desired);

        SubjectRef = subjectRef;
        EnvironmentInstanceId = environmentInstanceId;
        SlotName = slotName.Trim().ToLowerInvariant();
        Desired = desired;

        RaiseDomainEvent(new WorkloadInstanceCreatedDomainEvent(
            Id, type.ToString(), subjectRef.ToString(), environmentRef.Id, SlotName, desired.ToString()));
    }

    /// <summary>A placement of the given type, for a caller holding the type rather than choosing it.</summary>
    public static WorkloadInstance For(
        InstanceType type,
        EntityRef subjectRef,
        EntityRef environmentRef,
        Guid environmentInstanceId,
        string slotName,
        DesiredState desired,
        Guid ownerId,
        Guid? createdById) =>
        type switch
        {
            InstanceType.Component => new ComponentInstance(
                subjectRef, environmentRef, environmentInstanceId, slotName, desired, ownerId, createdById),
            InstanceType.Resource => new ResourceInstance(
                subjectRef, environmentRef, environmentInstanceId, slotName, desired, ownerId, createdById),
            _ => throw new OrchestratorDomainException($"{Article.CapitalBefore(type)} instance is not a workload placed in a slot.")
        };

    public override EntityRef ToRef() => EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Id);

    // ── Drift ──

    /// <summary>
    /// True when the latest drift check found what stands changed outside Lembos, for example by hand in the cloud or
    /// the cluster, and that check still describes what stands. Versions that differ are <see cref="IsOutOfDate"/>,
    /// not drift.
    /// </summary>
    public bool HasDrifted => Lifecycle == InstanceLifecycle.Live && CurrentDrift is { FoundDrift: true };

    public override bool IsOutOfDate => VersionsDiffer;

    /// <summary>What runs is not the versions it is asked to run. Only a live instance is compared.</summary>
    public bool VersionsDiffer => Lifecycle == InstanceLifecycle.Live && !Observed.Matches(Desired);

    /// <summary>What the latest drift check found here; null when no check has run.</summary>
    public DriftFinding? DriftFinding { get; private set; }

    /// <summary>The latest drift check's finding; null once the deployment it checked no longer stands.</summary>
    public DriftFinding? CurrentDrift =>
        DriftFinding is { } finding && Deployment?.MadeBy == finding.Checked ? finding : null;

    /// <summary>
    /// Records what a drift check found (ADR005). The finding is kept only when it checked the deployment that stands.
    /// A check of a deployment that ended while it ran found something about what is gone. The same finding again
    /// changes nothing.
    /// </summary>
    /// <remarks>
    /// A check read what stands, so it is the latest report on the instance and moves
    /// <see cref="Instance.ObservedAt"/>. It read no health, so the last time the instance was healthy stays as it was.
    /// </remarks>
    public void RecordDriftCheck(DriftFinding finding, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(finding);

        if (finding.Count < 0)
            throw new OrchestratorDomainException("A drift check finds no fewer than nothing.");
        if (Deployment?.MadeBy != finding.Checked || DriftFinding == finding)
            return;

        var previous = CurrentDrift;
        var previouslyDrifted = HasDrifted;
        DriftFinding = finding;

        if (ObservedAt is null || finding.CheckedAt > ObservedAt)
            ObservedAt = finding.CheckedAt;

        Touch(modifiedByUserId);

        // Said when drift is first found, and again only where other drift is found: the same drift found by every
        // scheduled check would tell its owners of it every few hours for as long as it lasted.
        if (HasDrifted && (!previouslyDrifted || previous?.Fingerprint != finding.Fingerprint))
        {
            RaiseDomainEvent(new WorkloadInstanceDriftDetectedDomainEvent(
                Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName, finding.MadeBy.Id, finding.Count));
        }
        else if (previouslyDrifted && !HasDrifted)
        {
            RaiseDomainEvent(new WorkloadInstanceDriftResolvedDomainEvent(
                Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName, nameof(DriftResolution.Check)));
        }
    }

    /// <summary>
    /// Whether a scheduled drift check is due here (ADR005): it is live, something stands to check, and no check has
    /// run within <paramref name="interval"/>. An interval of zero or less makes nothing due.
    /// </summary>
    public bool DriftCheckDue(DateTimeOffset now, TimeSpan interval) =>
        interval > TimeSpan.Zero
        && Lifecycle == InstanceLifecycle.Live
        && Deployment is not null
        && (DriftFinding is not { } latest || now - latest.CheckedAt >= interval);

    /// <summary>
    /// A deployment applies what its tool builds over what stood, so drift that a check found in the deployment it
    /// replaced is put back. The event says so, and the owners who were told about the drift learn that it has ended.
    /// </summary>
    protected override void Replaced(Deployment? replaced)
    {
        if (Lifecycle == InstanceLifecycle.Live && DriftFinding is { FoundDrift: true } finding
            && replaced?.MadeBy == finding.Checked)
        {
            RaiseDomainEvent(new WorkloadInstanceDriftResolvedDomainEvent(
                Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName, nameof(DriftResolution.Deployment)));
        }
    }

    /// <summary>
    /// True when nothing has been observed yet. This is not drift: a pending instance has not been acted on yet, and
    /// reporting it as drift would make every new instance look like a reconciliation failure.
    /// </summary>
    public bool AwaitingFirstObservation => Observed.IsAbsent && ObservedAt is null;

    public bool IsHealthy => Observed.Health == HealthStatus.Healthy;

    // ── Desired state ──

    /// <summary>
    /// Records new intent: what a release asks for. An identical state, provenance included, changes nothing. Any other
    /// state raises an event, because that is the signal that convergence work exists.
    /// </summary>
    public void SetDesiredState(DesiredState desired, Guid? modifiedByUserId)
    {
        if (desired is null)
            throw new OrchestratorDomainException("A desired state is required.");
        if (Lifecycle is InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown)
            throw new OrchestratorDomainException(
                $"Cannot change the desired state of {Article.Before(Lifecycle)} instance.");

        ValidateDesired(desired);

        // IsIdenticalTo rather than ==, because == is the drift comparison and ignores provenance.
        // Guarded on equality, this method silently refused any change that was only the spec or
        // environment version ref — which is exactly the change that records which declaration
        // produced this instance, and why that ref stayed null however faithfully a caller sent it.
        if (Desired.IsIdenticalTo(desired))
            return;

        var previous = Desired;
        Desired = desired;
        DesiredSetAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new WorkloadInstanceDesiredStateChangedDomainEvent(
            Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName,
            previous.ToString(), desired.ToString()));
    }

    // ── Observed state ──

    /// <summary>
    /// Records what the execution plane reports, and marks the instance Live on its first observation that finds
    /// something. A report that does not match intent makes it out of date, never drifted: drift is what a check finds
    /// (<see cref="RecordDriftCheck"/>).
    /// </summary>
    public void RecordObservedState(ObservedState observed, DateTimeOffset observedAt)
    {
        if (observed is null)
            throw new OrchestratorDomainException("An observed state is required.");
        if (Lifecycle == InstanceLifecycle.TornDown)
            throw new OrchestratorDomainException(
                "Cannot record observations against a terminated instance.");

        // Out-of-order reports are normal with several reporters and retries. Accepting a stale one
        // would overwrite a newer reading and could invent drift that no longer exists.
        if (observedAt < ObservedAt)
            return;

        var previous = Observed;

        Observed = observed;
        ObservedAt = observedAt;

        if (observed.Health == HealthStatus.Healthy)
            LastHealthyAt = observedAt;

        if (Lifecycle == InstanceLifecycle.Pending && !observed.IsAbsent)
        {
            Lifecycle = InstanceLifecycle.Live;
            RaiseDomainEvent(new WorkloadInstanceBecameLiveDomainEvent(
                Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName));
        }

        Touch(null);

        if (previous.Health != observed.Health)
        {
            RaiseDomainEvent(new WorkloadInstanceHealthChangedDomainEvent(
                Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName,
                previous.Health.ToString(), observed.Health.ToString(), observed.ReportedBy));
        }

        // No drift is said here: an observation is what Lembos applied, and only a drift check finds what changed
        // outside it (ADR005).
    }

    /// <summary>
    /// Records a health reading on its own. Health arrives from probes far more often than a version change, and from
    /// a different source, so this leaves the version pins alone.
    /// </summary>
    public void RecordHealthCheck(HealthStatus health, string? reportedBy, DateTimeOffset checkedAt)
    {
        if (!Enum.IsDefined(health))
            throw new OrchestratorDomainException($"Invalid health status '{health}'.");
        if (Lifecycle == InstanceLifecycle.TornDown)
            return;

        if (Observed.Health == health)
        {
            if (health == HealthStatus.Healthy)
                LastHealthyAt = checkedAt;

            return;
        }

        var previous = Observed.Health;
        Observed = Observed.WithHealth(health, reportedBy);
        ObservedAt = checkedAt;

        if (health == HealthStatus.Healthy)
            LastHealthyAt = checkedAt;

        Touch(null);

        RaiseDomainEvent(new WorkloadInstanceHealthChangedDomainEvent(
            Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName,
            previous.ToString(), health.ToString(), reportedBy));
    }

    // ── Lifecycle ──

    /// <summary>
    /// How long a teardown here waits before it destroys anything: the grace <paramref name="retention"/> declares,
    /// where something stands. Null for no wait.
    /// </summary>
    /// <remarks>
    /// A grace gives a person time to stop a teardown asked for by mistake, before what stands is lost. Where nothing
    /// ever stood, because no apply here completed, or where its state records no resources any more, there is nothing to
    /// lose, and the wait would only hold back the teardown of its environment (ADR012).
    /// </remarks>
    /// <param name="retention">The retention of the spec version that placed it; null for a component's.</param>
    /// <param name="stateHoldsNothing">Whether the state kept for it records no resources (<see cref="States.StateFile.HoldsNothing"/>).</param>
    public TimeSpan? GraceBeforeDestroy(RetentionPolicy? retention, bool stateHoldsNothing) =>
        Deployment is null || stateHoldsNothing ? null : retention?.OrphanGrace;

    public void StartTerminating(string reason, Guid? modifiedByUserId)
    {
        if (Lifecycle is InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown)
            throw new OrchestratorDomainException($"This instance is already {Lifecycle}.");

        Lifecycle = InstanceLifecycle.TearingDown;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new WorkloadInstanceTerminatingDomainEvent(
            Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName, reason));
    }

    /// <summary>
    /// Backs out of a termination whose destroy ended without taking anything away — failed, cancelled or
    /// refused — because somebody decided to keep it. It reads as it did before: live where something was
    /// observed, pending where nothing was. The caller makes sure no destroy is still in flight.
    /// </summary>
    public void Keep(Guid? modifiedByUserId)
    {
        if (Lifecycle != InstanceLifecycle.TearingDown)
            throw new OrchestratorDomainException($"Only a placement being taken away can be kept; this one is {Lifecycle}.");

        Lifecycle = ObservedAt is null ? InstanceLifecycle.Pending : InstanceLifecycle.Live;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new WorkloadInstanceKeptDomainEvent(Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName));
    }

    public void CompleteTermination(Guid? modifiedByUserId)
    {
        if (Lifecycle == InstanceLifecycle.TornDown)
            return;

        Lifecycle = InstanceLifecycle.TornDown;
        Observed = ObservedState.Nothing;
        ObservedAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new WorkloadInstanceTerminatedDomainEvent(
            Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName));
    }

    /// <summary>
    /// Tells the owners that the slot this placement is in was meant to be empty by <paramref name="deadline"/>, and
    /// the placement is still there. It changes nothing: past the deadline the platform removes nothing.
    /// </summary>
    public void MarkDrainOverdue(DateTimeOffset deadline)
    {
        if (Lifecycle == InstanceLifecycle.TornDown)
            return;

        RaiseDomainEvent(new WorkloadInstanceDrainOverdueDomainEvent(
            Id, SubjectRef.Type, SubjectRef.Id, EnvironmentRef.Id, SlotName, deadline));
    }

    /// <summary>
    /// Places a torn-down placement again, asked to be <paramref name="desired"/>, with nothing standing there yet. It
    /// is the same placement, so its deployments read as one line.
    /// </summary>
    public void Reinstate(DesiredState desired, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(desired);

        if (Lifecycle != InstanceLifecycle.TornDown)
            throw new OrchestratorDomainException($"Only a placement that was torn down is placed again; this one is {Lifecycle}.");

        ValidateDesired(desired);

        Lifecycle = InstanceLifecycle.Pending;
        Desired = desired;
        DesiredSetAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new WorkloadInstanceReinstatedDomainEvent(Id, SubjectRef.ToString(), EnvironmentRef.Id, SlotName));
    }

    /// <summary>What this type of workload may not pin; nothing by default.</summary>
    protected virtual void ValidateDesired(DesiredState desired)
    {
    }
}
