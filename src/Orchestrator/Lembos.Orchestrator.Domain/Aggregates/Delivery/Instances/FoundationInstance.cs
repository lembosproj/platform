using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// An environment's foundation: the landing zone its blueprint builds once, which every slot is built on and reads.
/// There is one per environment, with one state, whichever slot asked for it first.
/// </summary>
/// <remarks>
/// One instance rather than a copy on every slot, so one landing zone is one fact that goes out of date on its own.
/// Only an environment teardown takes it down. Tearing down a slot leaves it in place, even the last slot.
/// </remarks>
public sealed class FoundationInstance : EnvironmentInstance
{
    // EF Core
    private FoundationInstance() { }

    public FoundationInstance(EntityRef environmentRef, EnvironmentDesiredState desired, Guid ownerId, Guid? createdById)
        : base(InstanceType.Foundation, environmentRef, desired, ownerId, createdById)
    {
        RaiseDomainEvent(new EnvironmentInstanceCreatedDomainEvent(
            Id, environmentRef.Id, null, desired.EnvironmentVersionRef.Id));
    }

    protected override string? Slot => null;

    // ── Lifecycle ──

    /// <summary>Starts taking the foundation down: the last level an environment teardown destroys.</summary>
    public void StartTerminating(Guid? modifiedByUserId)
    {
        if (Lifecycle is InstanceLifecycle.Terminating or InstanceLifecycle.Terminated)
            return;

        Lifecycle = InstanceLifecycle.Terminating;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceTerminatingDomainEvent(Id, EnvironmentRef.Id, null));
    }

    public void CompleteTermination(Guid? modifiedByUserId)
    {
        if (Lifecycle == InstanceLifecycle.Terminated)
            return;

        Lifecycle = InstanceLifecycle.Terminated;
        Observed = EnvironmentObservedState.Nothing;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceTerminatedDomainEvent(Id, EnvironmentRef.Id, null));
    }

    /// <summary>
    /// Brings a torn-down foundation back, to be built again from <paramref name="desired"/>. A slot of a torn-down
    /// environment that is asked to exist again needs this first. It is the same instance, so its deployments read as
    /// one line.
    /// </summary>
    public void Reinstate(EnvironmentDesiredState desired, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(desired);

        if (Lifecycle != InstanceLifecycle.Terminated)
            throw new OrchestratorDomainException($"The foundation is {Lifecycle}. Only a torn-down one is reinstated.");

        ResetTo(desired);
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceReinstatedDomainEvent(
            Id, EnvironmentRef.Id, null, desired.EnvironmentVersionRef.Id));
    }
}
