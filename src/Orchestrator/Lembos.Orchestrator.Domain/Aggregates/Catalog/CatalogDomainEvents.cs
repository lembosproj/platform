using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

public record CatalogEntityOwnerChangedDomainEvent(
    Guid EntityId,
    string EntityType,
    Guid OldOwnerId,
    Guid NewOwnerId) : IDomainEvent
{
    public string EventName => "catalog-entity-owner-changed";

    public string Describe() => "Ownership moved to another group";
}

public record CatalogEntityArchivedDomainEvent(Guid EntityId, string EntityType) : IDomainEvent
{
    public string EventName => "catalog-entity-archived";

    public string Describe() => "Archived";
}

public record CatalogEntityRestoredDomainEvent(Guid EntityId, string EntityType) : IDomainEvent
{
    public string EventName => "catalog-entity-restored";

    public string Describe() => "Restored from the archive";
}

public record CatalogEntityRenamedDomainEvent(
    Guid EntityId,
    string EntityType,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EventName => "catalog-entity-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record CatalogEntityDescriptionChangedDomainEvent(
    Guid EntityId,
    string EntityType,
    string? OldDescription,
    string? NewDescription) : IDomainEvent
{
    public string EventName => "catalog-entity-description-changed";

    public string Describe() => (string.IsNullOrWhiteSpace(OldDescription), string.IsNullOrWhiteSpace(NewDescription)) switch
    {
        (true, false) => "Description added",
        (false, true) => "Description removed",
        _ => "Description changed"
    };
}

public record CatalogEntityTagsChangedDomainEvent(
    Guid EntityId,
    string EntityType,
    IReadOnlyList<string> OldTags,
    IReadOnlyList<string> NewTags) : IDomainEvent
{
    public string EventName => "catalog-entity-tags-changed";

    public string Describe() =>
        Delta("Tags", OldTags, NewTags, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Carries link URLs rather than <c>EntityLink</c> values, so the payload stays flat.</summary>
public record CatalogEntityLinksChangedDomainEvent(
    Guid EntityId,
    string EntityType,
    IReadOnlyList<string> OldLinkUrls,
    IReadOnlyList<string> NewLinkUrls) : IDomainEvent
{
    public string EventName => "catalog-entity-links-changed";

    public string Describe() => Delta("Links", OldLinkUrls, NewLinkUrls);
}

/// <summary>The sentences the Catalog types' own events share.</summary>
internal static class CatalogWording
{
    /// <summary>A move between containers the event names only by id, so the sentence says which way it went.</summary>
    public static string Moved(string container, Guid? from, Guid? to) =>
        (from, to) switch
        {
            (null, not null) => $"Placed in {Article.Before(container)}",
            (not null, null) => $"Taken out of its {container}",
            _ => $"Moved to another {container}"
        };

    /// <summary>
    /// How many dependencies were added and removed. It counts them rather than listing them, because each one is
    /// written with the id of its target, and an entry's sentence names no ids.
    /// </summary>
    public static string Dependencies(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var added = after.Except(before, StringComparer.Ordinal).Count();
        var removed = before.Except(after, StringComparer.Ordinal).Count();

        if (added == 0 && removed == 0)
            return "Dependencies reordered";

        var change = (added, removed) switch
        {
            ( > 0, 0) => $"{Number(added)} added",
            (0, > 0) => $"{Number(removed)} removed",
            _ => $"{Number(added)} added and {Number(removed)} removed"
        };

        return $"Dependencies changed: {change}; it now has {Count(after.Count, "dependency", "dependencies")}";
    }
}
