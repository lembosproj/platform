using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

/// <summary>A group execution took the lock on a state before planning or applying it.</summary>
public record StateFileLockedDomainEvent(Guid EntityId, string Address, string LockId, Guid HolderId) : IProgressEvent
{
    public string EntityType => DeliveryEntityTypes.StateFile;
    public string EventName => "state-file-locked";

    public string Describe() => "Locked by the work planning it";
}

/// <summary>The group execution holding a state released it.</summary>
public record StateFileUnlockedDomainEvent(Guid EntityId, string Address, string LockId, Guid HolderId) : IProgressEvent
{
    public string EntityType => DeliveryEntityTypes.StateFile;
    public string EventName => "state-file-unlocked";

    public string Describe() => "Released by the work that held it";
}

/// <summary>A group execution wrote a version of a state.</summary>
public record StateFileWrittenDomainEvent(Guid EntityId, string Address, long Serial, Guid HolderId) : IProgressEvent
{
    public string EntityType => DeliveryEntityTypes.StateFile;
    public string EventName => "state-file-written";

    public string Describe() => $"Serial {Serial} written";
}

/// <summary>Somebody released a lock that work left behind. It is the only state event the audit trail keeps.</summary>
public record StateFileForceUnlockedDomainEvent(Guid EntityId, string Address, string LockId, Guid HolderId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.StateFile;
    public string EventName => "state-file-force-unlocked";

    public string Describe() => "Lock that work left behind released by hand";
}
