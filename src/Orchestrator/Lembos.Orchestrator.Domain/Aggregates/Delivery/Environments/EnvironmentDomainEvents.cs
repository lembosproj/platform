using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

public record EnvironmentCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Stage,
    string Type) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-created";

    public string Describe() => $"Created as {EventWording.Name(Name)} at the {Stage} stage ({Term(Type)})";
}

// ── Versions ──

/// <summary>
/// Dispatched. A new version changes which slots should exist: a declared slot without an instance needs realising,
/// and a realised slot that the version no longer declares needs draining. One comparison, run both ways, finds both,
/// so neither is a separate event.
/// </summary>
public record EnvironmentVersionPublishedDomainEvent(
    Guid EntityId,
    string Name,
    Guid VersionId,
    string VersionTag,
    Guid? BlueprintVersionId,
    IReadOnlyList<string> SlotNames) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-version-published";

    public string Describe() => SlotNames.Count == 0
            ? $"Version {VersionTag} published with no slots"
            : $"Version {VersionTag} published with {Count(SlotNames.Count, "slot")}: {List(SlotNames)}";
}

public record EnvironmentVersionStatusChangedDomainEvent(
    Guid EntityId,
    Guid VersionId,
    string VersionTag,
    string PreviousStatus,
    string NewStatus,
    string? Reason = null) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-version-status-changed";

    public string Describe() => VersionStatusChanged("Version", VersionTag, PreviousStatus, NewStatus, Reason);
}

/// <summary>
/// Not dispatched, because nothing may pin a draft. The content hash shows in the trail whether the declaration changed
/// or only the notes did.
/// </summary>
public record EnvironmentVersionAmendedDomainEvent(
    Guid EntityId,
    Guid VersionId,
    string VersionTag,
    string? ContentHash) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-version-amended";

    public string Describe() => $"Draft version {VersionTag} revised";
}

/// <remarks>
/// The row is gone, so this event is the only record of the draft. Without it, the audit trail could not explain a
/// tag that disappears and later comes back on another version.
/// </remarks>
public record EnvironmentVersionDiscardedDomainEvent(
    Guid EntityId,
    Guid VersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-version-discarded";

    public string Describe() => $"Draft version {VersionTag} discarded, freeing its tag";
}

// ── Lifecycle ──

/// <summary>
/// Carries the stage because retiring production is the change most worth announcing. Not dispatched: archiving
/// leaves running instances alone.
/// </summary>
public record EnvironmentArchivedDomainEvent(
    Guid EntityId,
    string Name,
    string Stage,
    string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-archived";

    public string Describe() => Because($"Archived, at the {Stage} stage", Reason);
}

public record EnvironmentRestoredDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-restored";

    public string Describe() => "Restored from the archive";
}

public record EnvironmentReleasesFrozenDomainEvent(Guid EntityId, string Name, string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-releases-frozen";

    public string Describe() => Because("Releases frozen", Reason);
}

/// <summary>Dispatched. Every moving release is looked at again, so those that wait on the freeze go on.</summary>
public record EnvironmentReleasesUnfrozenDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-releases-unfrozen";

    public string Describe() => "Releases unfrozen, so the ones waiting go on";
}

public record EnvironmentRenamedDomainEvent(
    Guid EntityId,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record EnvironmentDescriptionChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.Environment;
    public string EventName => "environment-description-changed";

    public string Describe() => "Description changed";
}
