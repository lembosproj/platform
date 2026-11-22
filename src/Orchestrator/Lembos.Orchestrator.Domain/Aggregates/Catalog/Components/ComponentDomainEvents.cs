using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;

public record ComponentCreatedDomainEvent(
    Guid EntityId,
    string Name,
    Guid SoftwareSystemId,
    Guid BlueprintId,
    string Lifecycle) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-created";

    public string Describe() => $"Created as {EventWording.Name(Name)} ({Term(Lifecycle)})";
}

public record ComponentBlueprintChangedDomainEvent(
    Guid EntityId,
    Guid OldBlueprintId,
    Guid NewBlueprintId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-blueprint-changed";

    public string Describe() => "Switched to a different blueprint";
}

public record ComponentLifecycleChangedDomainEvent(
    Guid EntityId,
    string OldLifecycle,
    string NewLifecycle) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-lifecycle-changed";

    public string Describe() => Changed("Lifecycle", Term(OldLifecycle), Term(NewLifecycle));
}

public record ComponentSoftwareSystemChangedDomainEvent(
    Guid EntityId,
    Guid? OldSoftwareSystemId,
    Guid? NewSoftwareSystemId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-software-system-changed";

    public string Describe() => CatalogWording.Moved("software system", OldSoftwareSystemId, NewSoftwareSystemId);
}

public record ComponentParentChangedDomainEvent(
    Guid EntityId,
    Guid? OldParentComponentId,
    Guid? NewParentComponentId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-parent-changed";

    public string Describe() => (OldParentComponentId, NewParentComponentId) switch
    {
        (null, not null) => "Made part of another component",
        (not null, null) => "No longer part of another component",
        _ => "Moved under another component"
    };
}

/// <summary>Carries dependencies in their rendered form (<c>Provides api:…</c>), so the payload stays flat.</summary>
public record ComponentDependenciesChangedDomainEvent(
    Guid EntityId,
    IReadOnlyList<string> OldDependencies,
    IReadOnlyList<string> NewDependencies) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Component;
    public string EventName => "component-dependencies-changed";

    public string Describe() => CatalogWording.Dependencies(OldDependencies, NewDependencies);
}
