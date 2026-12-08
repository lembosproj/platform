using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Organization.Groups;

// ── Read models ──

/// <summary>A user seen through their membership of a group.</summary>
public sealed record GroupMemberDto(Guid Id, string Name, string Email);

/// <summary>
/// A group as a caller reads it.
/// <para>
/// The members are not part of this record. Membership is a join table and a group can have any number of members,
/// so the schema's <c>Group</c> type reads them as a batched field through
/// <see cref="IGroupReadStore.GetMembersForGroupsAsync"/>. A member <em>count</em> has its own batch and is not
/// counted from the members, so a list of groups with their sizes never loads the members themselves.
/// </para>
/// </summary>
public sealed record GroupModel(
    Guid Id,
    string Name,
    string? Description,
    GroupStatus Status,
    Guid? ParentGroupId,
    IReadOnlyList<string> Tags,
    IReadOnlyList<EntityLinkDto> Links,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IGroupReadStore
{
    Task<GroupModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<GroupModel>> ListAsync(ListGroupsQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<GroupModel>> ListPageAsync(
        ListGroupsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup. The schema calls it more often than any other lookup. Every owned entity has an
    /// <c>owner: Group</c> field, so a page of components resolves its owners through here in one query.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, GroupModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    Task<ILookup<Guid, GroupMemberDto>> GetMembersForGroupsAsync(
        IReadOnlyList<Guid> groupIds,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, int>> GetMemberCountsForGroupsAsync(
        IReadOnlyList<Guid> groupIds,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record GetGroupByIdQuery(Guid Id) : IQuery<GetGroupByIdQuery, GroupModel?>;

internal sealed class GetGroupByIdQueryHandler(IGroupReadStore store)
    : IRequestHandler<GetGroupByIdQuery, ValueTask<GroupModel?>>
{
    public async ValueTask<GroupModel?> Handle(GetGroupByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListGroupsQuery(
    string? Search = null,
    string? Status = null,
    Guid? ParentGroupId = null,
    Guid? MemberUserId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize)
    : IQuery<ListGroupsQuery, PagedResult<GroupModel>>;

internal sealed class ListGroupsQueryHandler(IGroupReadStore store)
    : IRequestHandler<ListGroupsQuery, ValueTask<PagedResult<GroupModel>>>
{
    public async ValueTask<PagedResult<GroupModel>> Handle(
        ListGroupsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListGroupsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListGroupsPageQuery(ListGroupsQuery Filter, PagingArguments Paging)
    : IQuery<ListGroupsPageQuery, Page<GroupModel>>;

internal sealed class ListGroupsPageQueryHandler(IGroupReadStore store)
    : IRequestHandler<ListGroupsPageQuery, ValueTask<Page<GroupModel>>>
{
    public async ValueTask<Page<GroupModel>> Handle(
        ListGroupsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}
