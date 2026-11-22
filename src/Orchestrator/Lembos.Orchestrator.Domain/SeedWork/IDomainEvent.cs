namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>A recorded fact about something an aggregate did. Each one becomes an audit entry (ADR003).</summary>
public interface IDomainEvent
{
    /// <summary>The aggregate root ID that raised this event.</summary>
    Guid EntityId { get; }

    /// <summary>Kebab-case type identifier.</summary>
    string EntityType { get; }

    /// <summary>Friendly kebab-case event name.</summary>
    string EventName { get; }

    /// <summary>
    /// One sentence saying what happened to the entity, from the facts this event carries. Its audit entry reads as
    /// this sentence. No actor and no time: the entry carries both.
    /// </summary>
    /// <remarks>
    /// A method rather than a property, so it is not serialised into the payload beside the facts it is written from.
    /// <see cref="EventWording"/> holds the phrases.
    /// </remarks>
    string Describe();

    /// <summary>
    /// What to call the entity, where this event carries a name its aggregate does not hold, such as a slot or an
    /// artifact's coordinate. Null everywhere else: an aggregate with a name of its own supplies it.
    /// </summary>
    /// <remarks>Implemented explicitly where it is, so it is not serialised beside the field it repeats.</remarks>
    string? EntityName => null;
}
