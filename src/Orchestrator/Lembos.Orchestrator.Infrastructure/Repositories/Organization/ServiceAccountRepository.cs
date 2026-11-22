using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class ServiceAccountRepository(OrchestratorDbContext context) : IServiceAccountRepository
{
    public IUnitOfWork UnitOfWork => context;

    public void Add(ServiceAccount account) => context.Principals.Add(account);

    public void Update(ServiceAccount account) => context.Principals.Update(account);

    public Task<ServiceAccount?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Principals.OfType<ServiceAccount>().FirstOrDefaultAsync(account => account.Id == id, ct);
}
