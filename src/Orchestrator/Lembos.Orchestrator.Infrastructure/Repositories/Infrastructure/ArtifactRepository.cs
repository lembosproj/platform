using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

internal sealed class ArtifactRepository(OrchestratorDbContext context) : IArtifactRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Artifact Add(Artifact artifact) => context.Artifacts.Add(artifact).Entity;

    public void Update(Artifact artifact) => context.Artifacts.Update(artifact);

    public Task<Artifact?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Artifacts.FirstOrDefaultAsync(artifact => artifact.Id == id, ct);

    public Task<Artifact?> GetByDigestAsync(string repository, string digest, CancellationToken ct = default) =>
        context.Artifacts.FirstOrDefaultAsync(
            artifact => artifact.Repository == repository && artifact.Digest == digest, ct);

    /// <summary>Leaves out quarantined and unavailable artifacts here, so no caller can ship one by mistake.</summary>
    public async Task<IReadOnlyList<Artifact>> GetDeployableForComponentAsync(
        Guid componentId,
        int limit = 50,
        CancellationToken ct = default)
    {
        var componentRef = EntityRef.To(Domain.Aggregates.Catalog.CatalogEntityTypes.Component, componentId);

        return await context.Artifacts
            .Where(artifact => artifact.ComponentRef == componentRef && artifact.Status == ArtifactStatus.Available)
            .OrderByDescending(artifact => artifact.PublishedAt)
            .Take(limit)
            .ToListAsync(ct);
    }
}
