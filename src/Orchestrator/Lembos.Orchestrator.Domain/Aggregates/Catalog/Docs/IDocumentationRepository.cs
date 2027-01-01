using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>Reads <see cref="Documentation"/> without the means to change it.</summary>
public interface IDocumentationReader
{
    /// <summary>The documentation of an entity, or null when no source was ever set for it.</summary>
    Task<Documentation?> GetBySubjectAsync(EntityRef subject, CancellationToken ct = default);

    /// <summary>How a read finds its documentation.</summary>
    Task<Documentation?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>The documentation whose source <paramref name="push"/> touched, whatever entity it is about.</summary>
    Task<IReadOnlyList<Documentation>> GetTouchedByAsync(DocumentationPush push, CancellationToken ct = default);
}

public interface IDocumentationRepository : IRepository<Documentation>, IDocumentationReader
{
    Documentation Add(Documentation documentation);

    void Update(Documentation documentation);
}
