using Lembos.Core.Activity;

namespace Lembos.Orchestrator.Application.Announcements;

/// <summary>
/// What a watching page is told when an aggregate raised domain events in a commit: which entity, of which
/// type, what happened to it, and the concurrency token it is now at.
/// </summary>
/// <remarks>
/// <b>Thin on purpose.</b> The page re-reads whatever it shows. This keeps one authority for what an entity is, and
/// a read model can change without the event shape having to change too (ADR013). The record carries only what lets a
/// page decide <i>whether</i> to re-read. The type lets a subscriber hear only about what they may read. The change
/// lets a list hear about rows that arrive and leave. The concurrency token lets a page that already shows it skip the
/// re-read after its own save.
/// </remarks>
/// <param name="Id">The aggregate that changed.</param>
/// <param name="Type">Its kebab-case type, as <c>IDomainEvent.EntityType</c> spells it.</param>
/// <param name="Change">One of <see cref="EntityChanges"/>.</param>
/// <param name="ConcurrencyToken">
/// The concurrency token after the commit. A page that re-reads will see this token.
/// </param>
/// <param name="At">When it was announced.</param>
/// <param name="Parents">
/// The entities whose pages also show this one: a workflow's subject, a component's system, an owned thing's owner.
/// The activity is announced on each of them as well as on the entity itself, so a page that follows its own id hears
/// about what is beneath it without naming any of it.
/// </param>
public sealed record EntityActivity(
    Guid Id,
    string Type,
    string Change,
    long ConcurrencyToken,
    DateTimeOffset At,
    IReadOnlyList<Guid> Parents);

/// <summary>Where activity goes after a commit succeeds.</summary>
public interface IEntityActivityChannel
{
    Task PublishAsync(EntityActivity activity, CancellationToken ct = default);

    /// <summary>Tells one person's open pages that their inbox changed, and nothing about what changed.</summary>
    Task PublishInboxAsync(Guid recipientId, CancellationToken ct = default);
}

/// <summary>Drops what it is given, for a host that composes no subscription transport.</summary>
internal sealed class DiscardedEntityActivityChannel : IEntityActivityChannel
{
    public Task PublishAsync(EntityActivity activity, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task PublishInboxAsync(Guid recipientId, CancellationToken ct = default) =>
        Task.CompletedTask;
}
