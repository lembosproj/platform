using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class GroupRepository(OrchestratorDbContext context) : IGroupRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Group Add(Group group) => context.Groups.Add(group).Entity;

    public void Update(Group group) => context.Groups.Update(group);

    public Task<Group?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Groups.FirstOrDefaultAsync(group => group.Id == id, ct);

    public Task<Group?> GetByNameAsync(string name, CancellationToken ct = default) =>
        context.Groups.FirstOrDefaultAsync(group => group.Name == name, ct);

    public Task<Group?> GetWithMembersAsync(Guid id, CancellationToken ct = default) =>
        context.Groups.Include(group => group.Members).FirstOrDefaultAsync(group => group.Id == id, ct);

    public Task<Group?> GetWithChildrenAsync(Guid id, CancellationToken ct = default) =>
        context.Groups.Include(group => group.ChildGroups).FirstOrDefaultAsync(group => group.Id == id, ct);

    /// <summary>
    /// The chain that ownership reach is intersected with. A chain cut short silently denies access that should be
    /// allowed.
    /// </summary>
    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid groupId, CancellationToken ct = default) =>
        AncestorWalk.ClimbAsync(
            id => context.Groups.AsNoTracking()
                .Where(group => group.Id == id)
                .Select(group => new AncestorWalk.Node(group.Id, group.ParentGroupId)),
            groupId, ct);

    /// <remarks>A level at a time, so a tree takes as many queries as it is deep, not as it is wide.</remarks>
    public async Task<IReadOnlyList<Guid>> GetSubtreeIdsAsync(Guid groupId, CancellationToken ct = default)
    {
        var subtree = new List<Guid> { groupId };
        var seen = new HashSet<Guid> { groupId };
        List<Guid> level = [groupId];

        while (level.Count > 0)
        {
            var parents = level;
            level = [.. (await context.Groups.AsNoTracking()
                    .Where(group => group.ParentGroupId != null && parents.Contains(group.ParentGroupId.Value))
                    .Select(group => group.Id)
                    .ToListAsync(ct))
                .Where(seen.Add)];
            subtree.AddRange(level);
        }

        return subtree;
    }
}
