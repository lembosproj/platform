using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;

public record BusinessDomainCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Type) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.BusinessDomain;
    public string EventName => "business-domain-created";

    public string Describe() => $"Created as {EventWording.Name(Name)} ({Term(Type)})";
}

public record BusinessDomainTypeChangedDomainEvent(
    Guid EntityId,
    string OldType,
    string NewType) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.BusinessDomain;
    public string EventName => "business-domain-type-changed";

    public string Describe() => Changed("Type", Term(OldType), Term(NewType));
}

public record BusinessDomainParentChangedDomainEvent(
    Guid EntityId,
    Guid? OldParentBusinessDomainId,
    Guid? NewParentBusinessDomainId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.BusinessDomain;
    public string EventName => "business-domain-parent-changed";

    public string Describe() => (OldParentBusinessDomainId, NewParentBusinessDomainId) switch
    {
        (null, not null) => "Placed under another business domain",
        (not null, null) => "Made a top-level business domain",
        _ => "Moved under another business domain"
    };
}
