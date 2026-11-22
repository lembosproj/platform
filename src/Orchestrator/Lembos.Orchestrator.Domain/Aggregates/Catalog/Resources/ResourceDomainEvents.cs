using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;

public record ResourceCreatedDomainEvent(
    Guid EntityId,
    string Name,
    Guid SoftwareSystemId,
    Guid BlueprintId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Resource;
    public string EventName => "resource-created";

    public string Describe() => $"Created as {EventWording.Name(Name)}";
}

public record ResourceBlueprintChangedDomainEvent(
    Guid EntityId,
    Guid OldBlueprintId,
    Guid NewBlueprintId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Resource;
    public string EventName => "resource-blueprint-changed";

    public string Describe() => "Switched to a different blueprint";
}

public record ResourceSoftwareSystemChangedDomainEvent(
    Guid EntityId,
    Guid? OldSoftwareSystemId,
    Guid? NewSoftwareSystemId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Resource;
    public string EventName => "resource-software-system-changed";

    public string Describe() => CatalogWording.Moved("software system", OldSoftwareSystemId, NewSoftwareSystemId);
}

public record ResourceDependenciesChangedDomainEvent(
    Guid EntityId,
    IReadOnlyList<string> OldDependencies,
    IReadOnlyList<string> NewDependencies) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Resource;
    public string EventName => "resource-dependencies-changed";

    public string Describe() => CatalogWording.Dependencies(OldDependencies, NewDependencies);
}

// No build-intent event lives here. Building a resource is a per-environment
// act — the same resource is built separately into every environment and slot
// that needs it — so that intent is a workflow's, against a WorkloadInstance.
// A definitional entity has no environment to request anything for.
