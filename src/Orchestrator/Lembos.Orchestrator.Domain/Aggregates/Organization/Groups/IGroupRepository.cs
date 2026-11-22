using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;

/// <summary>Reads <see cref="Group"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface IGroupReader
{
    Task<Group?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Group?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<Group?> GetWithMembersAsync(Guid id, CancellationToken ct = default);
    Task<Group?> GetWithChildrenAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The ancestor chain of <paramref name="groupId"/>, <b>including the group itself</b>, nearest first. The cycle
    /// check in <see cref="Group.ChangeParent"/> and <see cref="OwnershipAuthority.Reaches"/> both need it.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid groupId, CancellationToken ct = default);

    /// <summary>
    /// <paramref name="groupId"/> and every group below it, at any depth, nearest first. A webhook that covers
    /// subgroups hears of these groups, so it may be narrowed to them.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetSubtreeIdsAsync(Guid groupId, CancellationToken ct = default);
}

public interface IGroupRepository : IRepository<Group>, IGroupReader
{
    Group Add(Group group);
    void Update(Group group);
}
