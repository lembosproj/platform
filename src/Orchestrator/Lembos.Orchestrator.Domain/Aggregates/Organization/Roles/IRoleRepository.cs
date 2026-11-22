using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;

public interface IRoleRepository : IRepository<Role>
{
    Role Add(Role role);
    void Update(Role role);
    Task<Role?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Role?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<Role?> GetWithPermissionsAsync(Guid id, CancellationToken ct = default);
    Task<List<Role>> GetAllAsync(CancellationToken ct = default);
}
