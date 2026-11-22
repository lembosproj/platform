using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class SoftwareSystemRepository(OrchestratorDbContext context) : ISoftwareSystemRepository
{
    public IUnitOfWork UnitOfWork => context;

    public SoftwareSystem Add(SoftwareSystem entity) => context.SoftwareSystems.Add(entity).Entity;

    public void Update(SoftwareSystem entity) => context.SoftwareSystems.Update(entity);

    public Task<SoftwareSystem?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.SoftwareSystems.FirstOrDefaultAsync(system => system.Id == id, ct);

    public Task<SoftwareSystem?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.SoftwareSystems.FirstOrDefaultAsync(
            system => system.Name.Namespace == name.Namespace && system.Name.Name == name.Name, ct);
}
