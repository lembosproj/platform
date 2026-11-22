using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;

public record ApiCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Type,
    string Lifecycle,
    Guid? SoftwareSystemId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-created";

    public string Describe() => $"Created as {EventWording.Name(Name)}, {Article.Before(Term(Type))} contract ({Term(Lifecycle)})";
}

public record ApiTypeChangedDomainEvent(
    Guid EntityId,
    string OldType,
    string NewType) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-type-changed";

    public string Describe() => Changed("Type", Term(OldType), Term(NewType));
}

public record ApiLifecycleChangedDomainEvent(
    Guid EntityId,
    string OldLifecycle,
    string NewLifecycle) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-lifecycle-changed";

    public string Describe() => Changed("Lifecycle", Term(OldLifecycle), Term(NewLifecycle));
}

public record ApiSoftwareSystemChangedDomainEvent(
    Guid EntityId,
    Guid? OldSoftwareSystemId,
    Guid? NewSoftwareSystemId) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-software-system-changed";

    public string Describe() => CatalogWording.Moved("software system", OldSoftwareSystemId, NewSoftwareSystemId);
}

public record ApiSpecVersionPublishedDomainEvent(
    Guid EntityId,
    Guid SpecVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-spec-version-published";

    public string Describe() => $"Spec version {VersionTag} published";
}

public record ApiSpecVersionStatusChangedDomainEvent(
    Guid EntityId,
    Guid SpecVersionId,
    string VersionTag,
    string OldStatus,
    string NewStatus,
    string? Reason = null) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-spec-version-status-changed";

    public string Describe() => VersionStatusChanged("Spec version", VersionTag, OldStatus, NewStatus, Reason);
}

/// <summary>The content hash shows on the audit trail whether the body changed or only the notes did.</summary>
public record ApiSpecVersionAmendedDomainEvent(
    Guid EntityId,
    Guid SpecVersionId,
    string VersionTag,
    string? ContentHash) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-spec-version-amended";

    public string Describe() => $"Draft spec version {VersionTag} revised";
}

/// <summary>
/// The only record that the draft existed. Its row is deleted, and its tag can later come back on another version.
/// </summary>
public record ApiSpecVersionDiscardedDomainEvent(
    Guid EntityId,
    Guid SpecVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-spec-version-discarded";

    public string Describe() => $"Draft spec version {VersionTag} discarded, freeing its tag";
}
