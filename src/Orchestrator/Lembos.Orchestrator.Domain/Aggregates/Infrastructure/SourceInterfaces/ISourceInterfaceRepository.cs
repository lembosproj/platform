using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;

/// <summary>Reads <see cref="SourceInterface"/> without the means to change it.</summary>
public interface ISourceInterfaceReader
{
    /// <summary>What was last read of one level of a version, or null when nothing has been read.</summary>
    Task<SourceInterface?> GetAsync(Guid blueprintVersionId, EnvironmentLevel? level, CancellationToken ct = default);

    /// <summary>How an inspect finds its subject.</summary>
    Task<SourceInterface?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The ids of the readings of these versions at every level: the subjects of their inspects. It asks by version, so
    /// a discarded draft, which its blueprint no longer holds, brings no reading with it.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListIdsOfVersionsAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct = default);
}

public interface ISourceInterfaceRepository : IRepository<SourceInterface>, ISourceInterfaceReader
{
    SourceInterface Add(SourceInterface observation);

    void Update(SourceInterface observation);
}
