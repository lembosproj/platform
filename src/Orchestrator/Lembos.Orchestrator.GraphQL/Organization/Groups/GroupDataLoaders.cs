using Lembos.Orchestrator.Application.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Organization.Groups;

/// <remarks>
/// It lives here, not beside one consumer, because every owned entity resolves its <c>owner</c> through
/// <see cref="IGroupReadStore.GetByIdsAsync"/>.
/// </remarks>
internal static class GroupDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, GroupModel>> GetGroupByIdAsync(
        IReadOnlyList<Guid> keys,
        IGroupReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, GroupMemberDto>> GetMembersByGroupIdAsync(
        IReadOnlyList<Guid> keys,
        IGroupReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetMembersForGroupsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, int>> GetMemberCountByGroupIdAsync(
        IReadOnlyList<Guid> keys,
        IGroupReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetMemberCountsForGroupsAsync(keys, cancellationToken);
}
