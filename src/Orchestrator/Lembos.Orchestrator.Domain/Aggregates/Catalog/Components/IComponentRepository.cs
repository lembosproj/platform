using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;

/// <summary>Reads <see cref="Component"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface IComponentReader
{
    Task<Component?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Component?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);
    Task<List<Component>> FindByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default);

    /// <summary>
    /// Only the active components of a software system. A release assembled from a system ships what the system is
    /// now, and an archived component is not part of that.
    /// </summary>
    Task<IReadOnlyList<Component>> GetBySoftwareSystemAsync(
        Guid softwareSystemId,
        CancellationToken ct = default);

    /// <summary>
    /// The ancestor chain of <paramref name="componentId"/>, including itself, nearest first. It is for the cycle check
    /// in <see cref="Component.ChangeParent"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid componentId, CancellationToken ct = default);
}

public interface IComponentRepository : IRepository<Component>, IComponentReader
{
    Component Add(Component entity);
    void Update(Component entity);
}
