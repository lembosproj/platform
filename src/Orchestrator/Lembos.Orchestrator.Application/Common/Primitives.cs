using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Application.Common;

/// <summary>
/// A link carried on an entity's metadata, as it appears in the schema.
/// </summary>
/// <remarks>
/// It copies the domain's <c>EntityLink</c> deliberately, instead of reusing it. The domain type checks its invariants
/// again when it is constructed. That is right for a value being written and wrong for one being read back. And the
/// published schema should not change shape because a value object gained a rule.
/// </remarks>
public sealed record EntityLinkDto(string Url, string? Title = null, string? Icon = null, string? Type = null);

/// <summary>
/// One page of results, with enough context for a caller to request the next.
/// </summary>
/// <remarks>
/// This is the read stores' return shape. The GraphQL layer adapts it to a <c>CollectionSegment</c> instead of
/// exposing it directly, so <c>Page</c>/<c>PageSize</c> never reach the schema.
/// </remarks>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasNextPage => (long)Page * PageSize < TotalCount;

    public static PagedResult<T> Empty(int page, int pageSize) => new([], page, pageSize, 0);
}

/// <summary>Paging defaults shared by every list query, so callers see one consistent ceiling.</summary>
public static class Paging
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 200;
}

/// <summary>What type of principal an actor is.</summary>
/// <remarks>
/// It is carried, not inferred from the name. A machine can be called anything an administrator types, so a display
/// string cannot answer "was this changed by a person or by an integration". And that is the first question people ask
/// when a change looks unexpected.
/// </remarks>
public enum ActorType
{
    User,
    ServiceAccount
}

/// <summary>Who created or last changed an entity, resolved for display.</summary>
public sealed record ActorDto(Guid Id, string? Name, ActorType Type);

/// <summary>The audit stamp every persisted aggregate carries.</summary>
public sealed record AuditDto(
    DateTimeOffset CreatedAt,
    ActorDto? CreatedBy,
    DateTimeOffset? LastModifiedAt,
    ActorDto? LastModifiedBy,
    long ConcurrencyToken);

/// <summary>
/// Who started a version and when, and who published it and when. A list of versions shows this for each version.
/// </summary>
/// <param name="Reason">Why it was deprecated or withdrawn, if it was. Null for a version in any other state.</param>
public sealed record VersionAuditDto(
    DateTimeOffset CreatedAt,
    ActorDto? CreatedBy,
    DateTimeOffset? PublishedAt,
    ActorDto? PublishedBy,
    string? Reason);

/// <summary>Description, tags and links — the descriptive payload every catalog entity carries.</summary>
public sealed record CatalogMetadataDto(
    string? Description,
    IReadOnlyList<string> Tags,
    IReadOnlyList<EntityLinkDto> Links);

/// <summary>
/// One axis of a slot — the key/value pairs that place work, such as <c>country=DE</c>.
/// </summary>
/// <remarks>
/// It is shared, not defined per module. An Environment declares its slots with these, and a placement rule selects
/// on them. A second definition could drift until the two disagree about what a dimension is. One schema means one
/// type name, and that makes the disagreement impossible, not only discouraged.
/// </remarks>
public sealed record SlotDimensionDto(string Key, string Value);

/// <summary>One edge of the catalog graph: what an entity provides, consumes, or depends on.</summary>
public sealed record CatalogDependencyDto(string Type, string TargetType, Guid TargetId);

/// <summary>One section of a draft's readiness, as the version page's band shows it (ADR017).</summary>
/// <param name="Section">The section's title, as the version page titles its card.</param>
/// <param name="State">The worst state that any of its rules reached.</param>
/// <param name="Note">What those rules say. When there are several, they are joined.</param>
public sealed record ReadinessSectionDto(string Section, ReadinessState State, string Note)
{
    public static IReadOnlyList<ReadinessSectionDto> From(DraftReadiness readiness) =>
        [.. readiness.Sections.Select(section => new ReadinessSectionDto(section.Section, section.State, section.Note))];
}
