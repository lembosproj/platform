using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;

/// <summary>Reads <see cref="Resource"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface IResourceReader
{
    Task<Resource?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Resource?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);
    Task<List<Resource>> FindByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default);
}

public interface IResourceRepository : IRepository<Resource>, IResourceReader
{
    Resource Add(Resource entity);
    void Update(Resource entity);
}
