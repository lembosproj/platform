using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class ComponentRepository(OrchestratorDbContext context) : IComponentRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Component Add(Component entity) => context.Components.Add(entity).Entity;

    public void Update(Component entity) => context.Components.Update(entity);

    public Task<Component?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Components.FirstOrDefaultAsync(component => component.Id == id, ct);

    public Task<Component?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Components.FirstOrDefaultAsync(
            component => component.Name.Namespace == name.Namespace && component.Name.Name == name.Name, ct);

    public Task<List<Component>> FindByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default) =>
        context.Components.Where(component => ids.Contains(component.Id)).ToListAsync(ct);

    public async Task<IReadOnlyList<Component>> GetBySoftwareSystemAsync(
        Guid softwareSystemId,
        CancellationToken ct = default) =>
        await context.Components
            .Where(component => component.SoftwareSystemId == softwareSystemId
                && component.Status == ComponentStatus.Active)
            .OrderBy(component => component.Name.Namespace).ThenBy(component => component.Name.Name)
            .ToListAsync(ct);

    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid componentId, CancellationToken ct = default) =>
        AncestorWalk.ClimbAsync(
            id => context.Components.AsNoTracking()
                .Where(component => component.Id == id)
                .Select(component => new AncestorWalk.Node(component.Id, component.ParentComponentId)),
            componentId, ct);
}
