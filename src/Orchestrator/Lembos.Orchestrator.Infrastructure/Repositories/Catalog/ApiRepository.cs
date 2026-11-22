using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class ApiRepository(OrchestratorDbContext context) : IApiRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Api Add(Api entity) => context.Apis.Add(entity).Entity;

    public void Update(Api entity) => context.Apis.Update(entity);

    // Spec versions are inside the aggregate boundary, so they are loaded with it: publishing a version
    // has to see the existing ones to reject a duplicate tag.
    public Task<Api?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Apis.Include(api => api.Versions).FirstOrDefaultAsync(api => api.Id == id, ct);

    public Task<Api?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Apis
            .Include(api => api.Versions)
            .FirstOrDefaultAsync(api => api.Name.Namespace == name.Namespace && api.Name.Name == name.Name, ct);

    public Task<ApiSpecVersion?> GetSpecVersionByIdAsync(Guid specVersionId, CancellationToken ct = default) =>
        context.ApiSpecVersions.FirstOrDefaultAsync(version => version.Id == specVersionId, ct);
}
