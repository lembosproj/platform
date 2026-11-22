using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;

public record SoftwareSystemCreatedDomainEvent(
    Guid EntityId,
    string Name,
    Guid? BusinessDomainId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.SoftwareSystem;
    public string EventName => "software-system-created";

    public string Describe() => $"Created as {EventWording.Name(Name)}";
}

public record SoftwareSystemBusinessDomainChangedDomainEvent(
    Guid EntityId,
    Guid? OldBusinessDomainId,
    Guid? NewBusinessDomainId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.SoftwareSystem;
    public string EventName => "software-system-business-domain-changed";

    public string Describe() => CatalogWording.Moved("business domain", OldBusinessDomainId, NewBusinessDomainId);
}
