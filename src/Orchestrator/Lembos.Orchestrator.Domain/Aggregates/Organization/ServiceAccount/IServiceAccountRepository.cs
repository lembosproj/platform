using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;

public interface IServiceAccountRepository : IRepository<ServiceAccount>
{
    void Add(ServiceAccount account);
    void Update(ServiceAccount account);
    Task<ServiceAccount?> GetAsync(Guid id, CancellationToken ct = default);
}
