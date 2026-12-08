using GreenDonut.Data;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class GroupReadStore(OrchestratorDbContext context) : IGroupReadStore
{
    public async Task<GroupModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(group => group.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, GroupModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var groups = await Detailed().Where(group => ids.Contains(group.Id)).ToListAsync(ct);
        return groups.ToDictionary(group => group.Id, group => Map(group)!);
    }

    public async Task<ILookup<Guid, GroupMemberDto>> GetMembersForGroupsAsync(
        IReadOnlyList<Guid> groupIds,
        CancellationToken ct = default)
    {
        var groups = await context.Groups.AsNoTracking()
            .Include(group => group.Members)
            .Where(group => groupIds.Contains(group.Id))
            .ToListAsync(ct);

        return groups
            .SelectMany(group => group.Members
                .OrderBy(member => member.Name, StringComparer.Ordinal)
                .Select(member => (group.Id, Member: member)))
            .ToLookup(row => row.Id, row => new GroupMemberDto(row.Member.Id, row.Member.Name, row.Member.Email));
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetMemberCountsForGroupsAsync(
        IReadOnlyList<Guid> groupIds,
        CancellationToken ct = default)
    {
        // Counted in SQL rather than by loading the membership: a page of groups showing how big each one
        // is must not pull every member row to answer it.
        var counts = await context.Groups.AsNoTracking()
            .Where(group => groupIds.Contains(group.Id))
            .Select(group => new { group.Id, Count = group.Members.Count })
            .ToListAsync(ct);

        return counts.ToDictionary(row => row.Id, row => row.Count);
    }

    public async Task<PagedResult<GroupModel>> ListAsync(
        ListGroupsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<GroupModel>([.. items.Select(group => Map(group)!)], page, pageSize, total);
    }

    public async Task<Page<GroupModel>> ListPageAsync(
        ListGroupsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, group => Map(group));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Group> Listed(ListGroupsQuery query)
    {
        var source = context.Groups.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(group =>
                group.Name.Contains(term) || (group.Description != null && group.Description.Contains(term)));
        }

        if (Enum.TryParse<GroupStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(group => group.Status == status);
        if (query.ParentGroupId is { } parentId)
            source = source.Where(group => group.ParentGroupId == parentId);
        if (query.MemberUserId is { } memberId)
            source = source.Where(group => group.Members.Any(member => member.Id == memberId));

        return source
            .Include(group => group.CreatedBy)
            .Include(group => group.LastModifiedBy)
            .OrderBy(group => group.Name).ThenBy(group => group.Id);
    }

    // No Include of Members or ChildGroups: members are a batched field on the schema's Group type, and a group's
    // children are listed through `groups`, a page at a time.
    private IQueryable<Group> Detailed() =>
        context.Groups.AsNoTracking()
            .Include(group => group.CreatedBy)
            .Include(group => group.LastModifiedBy);

    private static GroupModel? Map(Group? group) =>
        group is null ? null : new GroupModel(
            group.Id,
            group.Name,
            group.Description,
            group.Status,
            group.ParentGroupId,
            [.. group.Tags],
            ReadStoreMapping.ToLinks(group.Links),
            ReadStoreMapping.ToAudit(group));
}
