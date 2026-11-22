using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances.EnvironmentInstanceWording;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

public record EnvironmentInstanceCreatedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName,
    Guid EnvironmentVersionId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-created";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} created";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>There is building to do.</summary>
public record EnvironmentInstanceDesiredStateChangedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName,
    Guid EnvironmentVersionId,
    Guid? BlueprintVersionId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-desired-state-changed";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} asked to build a new version of its environment";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>
/// Not dispatched. Binding is a fact recorded during realisation, and the provision that produced it is already
/// running, so nothing else has to react to learn where this slot landed.
/// </summary>
/// <param name="Key">The key the slot reaches the target under, such as <c>aws</c> or <c>aws.network</c>.</param>
public record EnvironmentInstanceTargetBoundDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string SlotName,
    Guid ExecutionTargetId,
    string Key) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-target-bound";

    public string Describe() => $"Slot {SlotName} bound to the execution target it reaches as {Key}";

    string? IDomainEvent.EntityName => SlotName;
}

/// <summary>
/// Anything waiting to wire into this slot, such as a component whose blueprint reads
/// <c>environment.outputs.vpc_id</c>, can now resolve.
/// </summary>
public record EnvironmentInstanceRealizationOutputsRecordedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string SlotName,
    IReadOnlyList<string> OutputNames) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-realization-outputs-recorded";

    public string Describe() => OutputNames.Count == 0
            ? $"Slot {SlotName} recorded no outputs"
            : $"Slot {SlotName} recorded {Count(OutputNames.Count, "output")}: {List(OutputNames)}";

    string? IDomainEvent.EntityName => SlotName;
}

public record EnvironmentInstanceBecameLiveDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-became-live";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} live";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>
/// A level fell behind what its version asks for, so a build would change it (ADR005). It is not drift: nothing
/// changed outside Lembos.
/// </summary>
public record EnvironmentInstanceOutOfDateDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName,
    string Desired,
    string Observed) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-out-of-date";

    public string Describe() => StateWording.OutOfDate(SlotName, Desired, Observed);

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>Dispatched: a level is built as its version asks again, so releases waiting on it can go on.</summary>
public record EnvironmentInstanceUpToDateDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-up-to-date";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} is up to date";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

public record EnvironmentInstanceHealthChangedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName,
    string PreviousHealth,
    string NewHealth) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-health-changed";

    public string Describe() => $"Health of {StateWording.Level(SlotName)} changed from {Term(PreviousHealth)} to {Term(NewHealth)}";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}
/// <summary>Everything placed here needs tearing down.</summary>
public record EnvironmentInstanceTerminatingDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-terminating";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} being torn down";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>
/// A torn-down level has been asked to exist again. Building it is the provision workflow's job, the same one a
/// publish starts.
/// </summary>
public record EnvironmentInstanceReinstatedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName,
    Guid EnvironmentVersionId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-reinstated";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} reinstated, to be built again";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

public record EnvironmentInstanceTerminatedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-terminated";

    public string Describe() => $"{Capital(StateWording.Level(SlotName))} torn down";

    string? IDomainEvent.EntityName => SlotName ?? "foundation";
}

/// <summary>
/// A slot was cordoned, drained or made schedulable again. Nothing is built: it says only where work may land.
/// </summary>
public record EnvironmentInstanceSlotStateChangedDomainEvent(
    Guid EntityId,
    Guid EnvironmentId,
    string SlotName,
    string PreviousState,
    string State,
    DateTimeOffset? DrainingUntil,
    string? Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.EnvironmentInstance;
    public string EventName => "environment-instance-slot-state-changed";

    public string Describe() => Because(State switch
    {
        "Cordoned" => $"Slot {SlotName} cordoned: nothing new is scheduled there",
        "Draining" => $"Slot {SlotName} draining: what is there has to leave"
                      + (DrainingUntil is { } until ? $", by {until:yyyy-MM-dd}" : string.Empty),
        "Schedulable" => $"Slot {SlotName} schedulable again",
        _ => $"Slot {SlotName} {Term(State)}"
    }, Reason);

    string? IDomainEvent.EntityName => SlotName;
}

internal static class EnvironmentInstanceWording
{
    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
