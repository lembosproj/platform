using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;

/// <summary>Reads <see cref="Artifact"/> without the means to change it.</summary>
/// <remarks>
/// A query takes this when it must ask the aggregate itself and not a projection (ADR008). Writes stay on
/// <see cref="IArtifactRepository"/>, which extends this.
/// </remarks>
public interface IArtifactReader
{
    Task<Artifact?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Finds an artifact by its real identity. CI can retry a push, so ingestion uses this to stay idempotent: the same
    /// digest resolves to the same artifact.
    /// </summary>
    Task<Artifact?> GetByDigestAsync(string repository, string digest, CancellationToken ct = default);

    /// <summary>
    /// Deployable artifacts for a component, newest first: what a developer picks from, and where a rollback looks for
    /// a previous good version. Quarantined and unavailable artifacts are left out, because offering one that cannot be
    /// deployed is worse than offering nothing.
    /// </summary>
    Task<IReadOnlyList<Artifact>> GetDeployableForComponentAsync(
        Guid componentId,
        int limit = 50,
        CancellationToken ct = default);
}

public interface IArtifactRepository : IRepository<Artifact>, IArtifactReader
{
    Artifact Add(Artifact artifact);
    void Update(Artifact artifact);
}
