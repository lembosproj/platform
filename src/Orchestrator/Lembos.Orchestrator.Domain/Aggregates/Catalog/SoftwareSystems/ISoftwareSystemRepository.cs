using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;

/// <summary>Reads <see cref="SoftwareSystem"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface ISoftwareSystemReader
{
    Task<SoftwareSystem?> GetAsync(Guid id, CancellationToken ct = default);
    Task<SoftwareSystem?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);
}

public interface ISoftwareSystemRepository : IRepository<SoftwareSystem>, ISoftwareSystemReader
{
    SoftwareSystem Add(SoftwareSystem entity);
    void Update(SoftwareSystem entity);
}
