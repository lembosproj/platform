using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// Turns a before and after pair of <see cref="CatalogMetadata"/> into one event per field that changed. Both Catalog
/// bases use it, so they share one definition of what counts as a change.
/// </summary>
internal static class CatalogMetadataDiff
{
    internal static IEnumerable<IDomainEvent> Between(
        Guid entityId,
        string entityType,
        CatalogMetadata before,
        CatalogMetadata after)
    {
        if (before.Description != after.Description)
        {
            yield return new CatalogEntityDescriptionChangedDomainEvent(
                entityId, entityType, before.Description, after.Description);
        }

        if (!before.Tags.SequenceEqual(after.Tags, StringComparer.OrdinalIgnoreCase))
        {
            yield return new CatalogEntityTagsChangedDomainEvent(
                entityId, entityType, before.Tags, after.Tags);
        }

        if (!before.Links.SequenceEqual(after.Links))
        {
            yield return new CatalogEntityLinksChangedDomainEvent(
                entityId,
                entityType,
                [.. before.Links.Select(link => link.Url)],
                [.. after.Links.Select(link => link.Url)]);
        }
    }
}
