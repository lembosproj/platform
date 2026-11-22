using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

/// <remarks>
/// The <c>GetWith*</c> overloads exist because a change must see the collection it changes. Adding a group to a user
/// whose groups are not loaded would insert a duplicate row instead of doing nothing.
/// </remarks>
internal sealed class UserRepository(OrchestratorDbContext context) : IUserRepository
{
    public IUnitOfWork UnitOfWork => context;

    public User Add(User user) => context.Users.Add(user).Entity;

    public void Update(User user) => context.Users.Update(user);

    public Task<User?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Users.FirstOrDefaultAsync(user => user.Id == id, ct);

    public Task<User?> GetByNameAsync(string name, CancellationToken ct = default) =>
        context.Users.FirstOrDefaultAsync(user => user.Name == name, ct);

    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default) =>
        context.Users.FirstOrDefaultAsync(user => user.Email == email, ct);

    public Task<User?> GetWithGroupsAsync(Guid id, CancellationToken ct = default) =>
        context.Users.Include(user => user.Groups).FirstOrDefaultAsync(user => user.Id == id, ct);

    public Task<User?> GetWithRolesAsync(Guid id, CancellationToken ct = default) =>
        context.Users.Include(user => user.Roles).FirstOrDefaultAsync(user => user.Id == id, ct);
}
