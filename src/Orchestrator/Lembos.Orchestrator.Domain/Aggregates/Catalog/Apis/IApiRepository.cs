using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;

/// <summary>Reads <see cref="Api"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface IApiReader
{
    Task<Api?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Api?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>Loads a spec version without its Api.</summary>
    Task<ApiSpecVersion?> GetSpecVersionByIdAsync(Guid specVersionId, CancellationToken ct = default);
}

public interface IApiRepository : IRepository<Api>, IApiReader
{
    Api Add(Api entity);
    void Update(Api entity);
}
