using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

public record BlueprintCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Type,
    string ToolType) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-created";

    public string Describe() => $"Created as {EventWording.Name(Name)} ({Term(Type)}, {Term(ToolType)})";
}

public record BlueprintRenamedDomainEvent(
    Guid EntityId,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record BlueprintVersionPublishedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag,
    string Source) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-published";

    public string Describe() => $"Version {VersionTag} published from {Excerpt(Source, 160)}";
}

/// <summary>
/// One event for every change of a version's status. It carries both statuses, so the audit trail keeps which change
/// happened.
/// </summary>
public record BlueprintVersionStatusChangedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag,
    string OldStatus,
    string NewStatus,
    string? Reason = null) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-status-changed";

    public string Describe() => VersionStatusChanged("Version", VersionTag, OldStatus, NewStatus, Reason);
}

/// <summary>A draft's content was revised in place.</summary>
/// <remarks>
/// Not dispatched, because nothing may pin a draft. The content hash shows whether the content changed or only the
/// notes.
/// </remarks>
public record BlueprintVersionAmendedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag,
    string? ContentHash) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-amended";

    public string Describe() => $"Draft version {VersionTag} revised";
}

/// <summary>A check read what one level of a draft's module needs of providers, and it changed (ADR011).</summary>
/// <remarks>
/// Not dispatched, as the other events about a draft are not: nothing resolves a draft. It is recorded so the trail
/// shows why a draft's readiness changed when nobody edited it.
/// </remarks>
/// <param name="Providers">Each as a module's providers map writes it, such as <c>aws</c> or <c>aws.dns</c>.</param>
/// <param name="Unreadable">Why its module could not be read, in place of any provider.</param>
public record BlueprintVersionProvidersReadDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag,
    string? Level,
    IReadOnlyList<string> Providers,
    string? Unreadable) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-providers-read";

    public string Describe() => Unreadable is not null
        ? $"Providers of draft version {VersionTag}{AtLevel} could not be read"
        : Providers.Count == 0
            ? $"Draft version {VersionTag}{AtLevel} needs no provider"
            : $"Draft version {VersionTag}{AtLevel} needs {string.Join(", ", Providers)}";

    private string AtLevel => Level switch
    {
        null => string.Empty,
        nameof(EnvironmentLevel.Slot) => " (slot level)",
        _ => " (foundation)"
    };
}

/// <summary>A draft was abandoned and removed, freeing its tag.</summary>
/// <remarks>
/// The only record of the fact, because the row is gone. Without it the audit trail would show a tag appear, disappear
/// and later return on another version, with nothing to explain the gap.
/// </remarks>
public record BlueprintVersionDiscardedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-discarded";

    public string Describe() => $"Draft version {VersionTag} discarded, freeing its tag";
}

/// <summary>
/// Dispatched, unlike most of this Module's events. A version that becomes unreachable (its tag deleted upstream, its
/// registry credentials expired, its digest moved) breaks anything pinned to it. The platform team needs to know while
/// it is true, not when a deployment fails hours later.
/// </summary>
/// <param name="CheckId">
/// The check that found it (its group execution), so a notice about it can open the check. Null for an answer that no
/// check recorded, such as a directory sync's.
/// </param>
public record BlueprintVersionAvailabilityChangedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string VersionTag,
    string OldAvailability,
    string NewAvailability,
    string? Message,
    Guid? CheckId = null) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-availability-changed";

    public string Describe() => Because(
        Changed($"Version {VersionTag}'s availability", Term(OldAvailability), Term(NewAvailability)), Excerpt(Message));
}

public record BlueprintDeprecatedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-deprecated";

    public string Describe() => Because("Deprecated", Reason);
}

public record BlueprintArchivedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-archived";

    public string Describe() => Because("Archived", Reason);
}

public record BlueprintRestoredDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-restored";

    public string Describe() => "Restored from the archive";
}

/// <summary>
/// Dispatched: a check of a version's artifact is needed. Raised when a version is drafted, when a draft is re-pointed
/// at another artifact, and when somebody asks.
/// </summary>
public record BlueprintVersionCheckRequestedDomainEvent(
    Guid EntityId,
    Guid VersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-check-requested";

    public string Describe() => $"Check of version {VersionTag}'s artifact requested";
}

/// <summary>
/// A check of a version ended without answering what it was asked: it could not ask, or there was nothing to fetch.
/// The ask is closed and the last answer stays. Asking again is a person's decision (ADR018).
/// </summary>
public record BlueprintVersionCheckRequestClosedDomainEvent(
    Guid EntityId,
    Guid VersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-version-check-request-closed";

    public string Describe() => $"Check of version {VersionTag}'s artifact ended unanswered";
}

public record BlueprintDescriptionChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-description-changed";

    public string Describe() => "Description changed";
}

public record BlueprintToolTypeChangedDomainEvent(
    Guid EntityId,
    string Name,
    string OldToolType,
    string NewToolType) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Blueprint;
    public string EventName => "blueprint-tool-type-changed";

    public string Describe() => Changed("Tool type", Term(OldToolType), Term(NewToolType));
}
