using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// Gives the unit-of-work behavior the ambient <see cref="IUnitOfWork"/> without the Application layer naming a
/// DbContext.
/// </summary>
/// <remarks>
/// Handlers themselves never call <c>SaveChangesAsync</c>. The pipeline applies one commit per command, and that keeps
/// an aggregate's invariants and its domain events in the same transaction.
/// </remarks>
public interface IUnitOfWorkAccessor
{
    IUnitOfWork UnitOfWork { get; }
}

/// <summary>
/// Which aggregates changed during the unit of work that just committed.
/// </summary>
/// <remarks>
/// <b>The behaviour that performs the commit reads it after the commit.</b> A watching page has to be told that
/// something changed. The two obvious places to tell it from are both wrong. A handler announces before the transaction
/// is committed, so a page reads again before the change is visible. And this host's registration never finds an EF
/// interceptor at all. That failure is silent: no error appears, and the subscription never yields.
/// <para>
/// Drained rather than read, so one commit's activity is announced once. A second call returns nothing.
/// </para>
/// </remarks>
public interface IEntityActivitySource
{
    IReadOnlyList<EntityActivity> DrainActivity();

    /// <summary>
    /// Whose inboxes the commit changed. They are told on a topic of their own, not the entity's, because nobody else
    /// may learn what is in them (ADR019).
    /// </summary>
    IReadOnlyCollection<Guid> DrainInboxes();
}
