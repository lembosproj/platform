using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class RoleRepository(OrchestratorDbContext context) : IRoleRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Role Add(Role role) => context.Roles.Add(role).Entity;

    public void Update(Role role) => context.Roles.Update(role);

    public Task<Role?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Roles.FirstOrDefaultAsync(role => role.Id == id, ct);

    public Task<Role?> GetByNameAsync(string name, CancellationToken ct = default) =>
        context.Roles.FirstOrDefaultAsync(role => role.Name == name, ct);

    // Permissions are a converted column rather than a navigation, so they arrive with the row; the
    // separate overload exists to keep the interface honest about intent.
    public Task<Role?> GetWithPermissionsAsync(Guid id, CancellationToken ct = default) =>
        context.Roles.FirstOrDefaultAsync(role => role.Id == id, ct);

    public Task<List<Role>> GetAllAsync(CancellationToken ct = default) =>
        context.Roles.OrderBy(role => role.Name).ToListAsync(ct);
}
