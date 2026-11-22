using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class BusinessDomainRepository(OrchestratorDbContext context) : IBusinessDomainRepository
{
    public IUnitOfWork UnitOfWork => context;

    public BusinessDomain Add(BusinessDomain entity) => context.BusinessDomains.Add(entity).Entity;

    public void Update(BusinessDomain entity) => context.BusinessDomains.Update(entity);

    public Task<BusinessDomain?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.BusinessDomains.FirstOrDefaultAsync(domain => domain.Id == id, ct);

    public Task<BusinessDomain?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.BusinessDomains.FirstOrDefaultAsync(
            domain => domain.Name.Namespace == name.Namespace && domain.Name.Name == name.Name, ct);

    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid domainId, CancellationToken ct = default) =>
        AncestorWalk.ClimbAsync(
            id => context.BusinessDomains.AsNoTracking()
                .Where(domain => domain.Id == id)
                .Select(domain => new AncestorWalk.Node(domain.Id, domain.ParentBusinessDomainId)),
            domainId, ct);

    public Task<bool> HasChildDomainsAsync(Guid domainId, CancellationToken ct = default) =>
        context.BusinessDomains.AnyAsync(domain => domain.ParentBusinessDomainId == domainId, ct);
}
