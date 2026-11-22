namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// Returns tracked aggregates and nothing else: no projections, no read models (ADR003). No repository calls
/// <c>SaveChangesAsync</c>. The pipeline commits once per command, so a repository cannot save half of a handler's
/// work.
/// </summary>
public interface IRepository<T> where T : IAggregateRoot
{
    IUnitOfWork UnitOfWork { get; }
}
