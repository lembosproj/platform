using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

public record WorkloadInstanceCreatedDomainEvent(
    Guid EntityId,
    string Type,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    string Desired) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-created";

    public string Describe() => $"Created for {Article.Before(Term(Type))} in slot {SlotName}";
}

/// <summary>New intent: convergence work exists.</summary>
public record WorkloadInstanceDesiredStateChangedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    string PreviousDesired,
    string NewDesired) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-desired-state-changed";

    public string Describe() => StateWording.DesiredChanged(SlotName, PreviousDesired, NewDesired);
}

public record WorkloadInstanceBecameLiveDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-became-live";

    public string Describe() => $"Live in slot {SlotName}";
}

/// <summary>
/// Dispatched. A drift check found what stands changed outside Lembos (ADR005): the first drift found since what stands
/// was deployed, or other drift than the check before found. Its owners and webhooks are told (ADR019, ADR020). The
/// same drift found again raises nothing, so they are told about it once.
/// </summary>
/// <param name="CheckId">The drift check that found it: its group execution.</param>
/// <param name="Count">How many resources it found changed, gone or extra.</param>
public record WorkloadInstanceDriftDetectedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    Guid CheckId,
    int Count) : IDomainEvent
{
    /// <summary>Its name in the audit trail, where drift check retention reads which checks reported drift.</summary>
    public const string Name = "instance-drift-detected";

    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => Name;

    public string Describe() => StateWording.Drifted(SlotName, Count);
}

/// <summary>
/// Dispatched. The drift has ended: a drift check found nothing changed outside Lembos, or a deployment put back what
/// its tool builds. The owners who were told about the drift learn that it has ended.
/// </summary>
/// <param name="ResolvedBy">A <see cref="DriftResolution"/>: <c>Check</c> or <c>Deployment</c>.</param>
public record WorkloadInstanceDriftResolvedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    string ResolvedBy) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-drift-resolved";

    public string Describe() => ResolvedBy == nameof(DriftResolution.Deployment)
        ? $"Drift in slot {SlotName} put back by a deployment"
        : $"Drift in slot {SlotName} resolved: a check found nothing changed outside Lembos";
}

/// <summary>What ended a placement's drift.</summary>
public enum DriftResolution
{
    /// <summary>A drift check found nothing changed outside Lembos.</summary>
    Check = 1,

    /// <summary>A deployment applied what its tool builds over what had changed.</summary>
    Deployment = 2
}

public record WorkloadInstanceHealthChangedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    string OldHealth,
    string NewHealth,
    string? ReportedBy) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-health-changed";

    public string Describe() => ReportedBy is { Length: > 0 } reporter
            ? $"Health in slot {SlotName} changed from {Term(OldHealth)} to {Term(NewHealth)}, as {reporter} reported"
            : $"Health in slot {SlotName} changed from {Term(OldHealth)} to {Term(NewHealth)}";
}

/// <summary>The execution plane has to remove what is running.</summary>
public record WorkloadInstanceTerminatingDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName,
    string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-terminating";

    public string Describe() => Because($"Being removed from slot {SlotName}", Reason);
}

public record WorkloadInstanceTerminatedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-terminated";

    public string Describe() => $"Removed from slot {SlotName}";
}

/// <summary>
/// The slot a placement is in was meant to be empty by its drain's deadline, and the placement is still there. Its
/// owners are told, and nothing is removed.
/// </summary>
public record WorkloadInstanceDrainOverdueDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    Guid EnvironmentId,
    string SlotName,
    DateTimeOffset Deadline) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-drain-overdue";

    public string Describe() => $"Still in slot {SlotName}, which was meant to be empty by {Deadline:yyyy-MM-dd}";
}

/// <summary>A torn-down placement placed again: the same record, asked for what the spec version now says.</summary>
public record WorkloadInstanceReinstatedDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-reinstated";

    public string Describe() => $"Placed again in slot {SlotName} after it was torn down";
}

/// <summary>
/// A placement kept after all: its teardown ended without taking it away, and somebody chose to keep it.
/// </summary>
public record WorkloadInstanceKeptDomainEvent(
    Guid EntityId,
    string Subject,
    Guid EnvironmentId,
    string SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.WorkloadInstance;
    public string EventName => "instance-kept";

    public string Describe() => $"Kept in slot {SlotName} after its teardown ended without removing it";
}
