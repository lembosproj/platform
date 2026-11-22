using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

public record PlacementRuleCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Mode) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-created";

    public string Describe() => $"Created as {EventWording.Name(Name)} ({Term(Mode)})";
}

/// <summary>
/// Dispatched. A changed rule may change which instances should exist, and only resolving again finds out. It never
/// moves an instance that already exists.
/// </summary>
public record PlacementRuleChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-changed";

    public string Describe() => "Its conditions changed, so placement is worked out again";
}

/// <summary>Dispatched. A suspended rule admits nothing, so placement may now resolve differently.</summary>
public record PlacementRuleSuspendedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-suspended";

    public string Describe() => Because("Suspended, so it admits nothing", Reason);
}

/// <summary>Dispatched.</summary>
public record PlacementRuleResumedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-resumed";

    public string Describe() => "Resumed, so it admits workloads again";
}

/// <summary>Dispatched.</summary>
public record PlacementRuleArchivedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-archived";

    public string Describe() => Because("Archived", Reason);
}

/// <summary>Dispatched.</summary>
public record PlacementRuleRestoredDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-restored";

    public string Describe() => "Restored from the archive";
}

public record PlacementRuleRenamedDomainEvent(
    Guid EntityId,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record PlacementRuleDescriptionChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.PlacementRule;
    public string EventName => "placement-rule-description-changed";

    public string Describe() => "Description changed";
}
