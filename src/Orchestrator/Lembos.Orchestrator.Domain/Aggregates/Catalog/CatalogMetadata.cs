using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// The description, tags and external links every Catalog type carries. It is a value object because both Catalog
/// bases, <see cref="CatalogEntity"/> and <see cref="VersionedCatalogEntity{TVersion}"/>, need it.
/// </summary>
public sealed class CatalogMetadata : ValueObject
{
    /// <summary>
    /// A new instance each time, not a shared static. This is an EF owned type, and when two aggregates hold the same
    /// owned instance, the change tracker cannot tell which owner a change belongs to.
    /// </summary>
    public static CatalogMetadata Empty => new(null, null, null);

    public string? Description { get; private set; }

    private readonly List<string> _tags = [];
    public IReadOnlyList<string> Tags => _tags.AsReadOnly();

    private readonly List<EntityLink> _links = [];
    public IReadOnlyList<EntityLink> Links => _links.AsReadOnly();

    // EF Core
    private CatalogMetadata() { }

    public CatalogMetadata(
        string? description,
        IEnumerable<string>? tags,
        IEnumerable<EntityLink>? links)
    {
        Description = string.IsNullOrWhiteSpace(description) ? null : description;

        if (tags is not null)
        {
            _tags.AddRange(tags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (links is not null)
            _links.AddRange(links);
    }

    public CatalogMetadata WithDescription(string? description) =>
        new(description, _tags, _links);

    public CatalogMetadata WithTags(IEnumerable<string>? tags) =>
        new(Description, tags, _links);

    public CatalogMetadata WithLinks(IEnumerable<EntityLink>? links) =>
        new(Description, _tags, links);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Description;

        // Tags are a set, not a sequence — the same tags in a different order
        // describe the same entity, so ordering here keeps equality from
        // depending on insertion order.
        foreach (var tag in _tags.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase))
            yield return tag;

        // Links are ordered — a catalog page renders them in the order given,
        // so reordering them is a real change.
        foreach (var link in _links)
            yield return link;
    }
}
