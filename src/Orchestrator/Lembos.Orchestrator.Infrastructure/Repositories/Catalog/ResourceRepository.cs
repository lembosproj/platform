using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class ResourceRepository(OrchestratorDbContext context) : IResourceRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Resource Add(Resource entity) => context.Resources.Add(entity).Entity;

    public void Update(Resource entity) => context.Resources.Update(entity);

    public Task<Resource?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Resources.FirstOrDefaultAsync(resource => resource.Id == id, ct);

    public Task<Resource?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Resources.FirstOrDefaultAsync(
            resource => resource.Name.Namespace == name.Namespace && resource.Name.Name == name.Name, ct);

    public Task<List<Resource>> FindByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default) =>
        context.Resources.Where(resource => ids.Contains(resource.Id)).ToListAsync(ct);
}
