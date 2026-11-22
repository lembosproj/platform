namespace Lembos.Portal.Components.Shared;

/// <summary>Something the Orchestrator committed, announced to whoever follows it.</summary>
/// <remarks>
/// Small on purpose. The page re-reads, and this record only says whether it should (ADR013).
/// <see cref="ConcurrencyToken"/> is the concurrency token after the commit, which a page compares with the token it
/// already shows.
/// </remarks>
/// <param name="Id">The aggregate that changed.</param>
/// <param name="Type">Its kebab-case type, as the Orchestrator spells it.</param>
/// <param name="Change">One of <c>EntityChanges</c>: created, changed, archived, restored, deleted.</param>
/// <param name="ConcurrencyToken">The token that a page will see if it re-reads now.</param>
public sealed record EntityActivity(Guid Id, string Type, string Change, long ConcurrencyToken, DateTimeOffset At);

/// <summary>
/// What a page follows: one entity by id, or the rows of one type that appear or disappear.
/// </summary>
/// <remarks>
/// Following an id hears about that entity and everything beneath it (its runs, its instances, the releases that
/// carry it, the things it owns), because the server announces a change on every parent of what changed. Following a
/// type hears only about rows that are created, archived, restored or deleted. A list cannot learn about those from
/// the rows it already follows. For the inbox type, it also hears about every change to anybody's inbox, by the
/// person's id (ADR019).
/// </remarks>
public sealed record ActivityKey
{
    private ActivityKey(Guid? entityId, string? entityType)
    {
        EntityId = entityId;
        EntityType = entityType;
    }

    public Guid? EntityId { get; }

    public string? EntityType { get; }

    public static ActivityKey Entity(Guid id) => new(id, null);

    public static ActivityKey Type(string entityType) => new(null, entityType);

    public override string ToString() => EntityId is { } id ? id.ToString() : $"type:{EntityType}";
}
