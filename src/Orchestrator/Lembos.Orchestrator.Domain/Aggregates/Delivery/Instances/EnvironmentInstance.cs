using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// A built level of an environment's blueprint (ADR005): its <see cref="FoundationInstance"/>, the landing zone every
/// slot is built on, and a <see cref="SlotInstance"/> per slot.
/// </summary>
/// <remarks>
/// What the environment builds, not what is placed in it. Workloads are built on these levels, never on each other.
/// Each level goes out of date on its own, because its <see cref="Desired"/> and <see cref="Observed"/> name what that
/// level alone is built from.
/// </remarks>
public abstract class EnvironmentInstance : Instance
{
    public EnvironmentDesiredState Desired { get; private set; } = null!;
    public EnvironmentObservedState Observed { get; protected set; } = EnvironmentObservedState.Nothing;

    // EF Core
    protected EnvironmentInstance() { }

    protected EnvironmentInstance(
        InstanceType type, EntityRef environmentRef, EnvironmentDesiredState desired, Guid ownerId, Guid? createdById)
        : base(type, environmentRef, ownerId, createdById)
    {
        Desired = desired ?? throw new OrchestratorDomainException("An environment instance must have a desired state.");
    }

    /// <summary>The slot this level is, which its events name; null for the foundation.</summary>
    protected abstract string? Slot { get; }

    /// <summary>How this level reads in a message: the foundation, or a slot by name.</summary>
    protected string Named => Slot is { } slot ? $"Slot '{slot}'" : "The foundation";

    public override EntityRef ToRef() => EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Id);

    /// <summary>
    /// True when what is built here is not what its version asks for, so a build would change it (ADR005). Only a live
    /// level can be out of date: a pending one has nothing to be behind.
    /// </summary>
    public override bool IsOutOfDate => IsLive && !Observed.Matches(Desired);

    // ── Intent ──

    /// <summary>
    /// Records what this level should be built from. An unchanged state changes nothing, so a retried resolution does
    /// not announce convergence work that does not exist.
    /// </summary>
    public void SetDesiredState(EnvironmentDesiredState desired, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(desired);

        if (Lifecycle is InstanceLifecycle.Terminating or InstanceLifecycle.Terminated)
            throw new OrchestratorDomainException($"{Named} is {Lifecycle} and cannot be given a new desired state.");

        var wasOutOfDate = IsOutOfDate;

        if (Desired == desired)
            return;

        Desired = desired;
        DesiredSetAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceDesiredStateChangedDomainEvent(
            Id, EnvironmentRef.Id, Slot, desired.EnvironmentVersionRef.Id, desired.BlueprintVersionRef?.Id));

        if (!wasOutOfDate && IsOutOfDate)
            RaiseOutOfDate();
    }

    /// <summary>Asks this level to be built again from <paramref name="desired"/>, with nothing standing yet.</summary>
    protected void ResetTo(EnvironmentDesiredState desired)
    {
        Desired = desired;
        DesiredSetAt = DateTimeOffset.UtcNow;
        Observed = EnvironmentObservedState.Nothing;
        ObservedAt = null;
        // What was healthy was torn down. Kept, it read as the new build's own health before anything was built.
        LastHealthyAt = null;
        Lifecycle = InstanceLifecycle.Pending;
    }

    // ── Observation ──

    /// <summary>
    /// Records what the execution plane found. An observation no newer than the last one is ignored, so a report that
    /// arrives out of order cannot overwrite a newer reading.
    /// </summary>
    public void RecordObservedState(
        EnvironmentObservedState observed,
        DateTimeOffset observedAt,
        Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(observed);

        if (observedAt <= ObservedAt)
            return;

        var wasOutOfDate = IsOutOfDate;
        var previousHealth = Observed.Health;

        Observed = observed;
        ObservedAt = observedAt;

        if (observed.Health == HealthStatus.Healthy)
            LastHealthyAt = observedAt;

        if (Lifecycle == InstanceLifecycle.Pending && !observed.IsAbsent)
        {
            Lifecycle = InstanceLifecycle.Live;
            RaiseDomainEvent(new EnvironmentInstanceBecameLiveDomainEvent(Id, EnvironmentRef.Id, Slot));
        }

        Touch(modifiedByUserId);

        if (observed.Health != previousHealth)
            RaiseHealthChanged(previousHealth, observed.Health);

        switch (wasOutOfDate, IsOutOfDate)
        {
            case (false, true):
                RaiseOutOfDate();
                break;
            case (true, false):
                RaiseDomainEvent(new EnvironmentInstanceUpToDateDomainEvent(Id, EnvironmentRef.Id, Slot));
                break;
        }
    }

    /// <summary>
    /// Records a health reading. It does not touch the version pins, so it cannot make the level out of date.
    /// </summary>
    public void RecordHealthCheck(
        HealthStatus health,
        string? reportedBy,
        DateTimeOffset checkedAt,
        Guid? modifiedByUserId)
    {
        if (!Enum.IsDefined(health))
            throw new OrchestratorDomainException($"Invalid health status '{health}'.");

        var previous = Observed.Health;

        Observed = Observed.WithHealth(health, reportedBy);
        ObservedAt = checkedAt;

        if (health == HealthStatus.Healthy)
            LastHealthyAt = checkedAt;

        Touch(modifiedByUserId);

        if (health != previous)
            RaiseHealthChanged(previous, health);
    }

    private void RaiseOutOfDate() =>
        RaiseDomainEvent(new EnvironmentInstanceOutOfDateDomainEvent(
            Id, EnvironmentRef.Id, Slot, Desired.ToString(), Observed.ToString()));

    private void RaiseHealthChanged(HealthStatus previous, HealthStatus current) =>
        RaiseDomainEvent(new EnvironmentInstanceHealthChangedDomainEvent(
            Id, EnvironmentRef.Id, Slot, previous.ToString(), current.ToString()));
}
