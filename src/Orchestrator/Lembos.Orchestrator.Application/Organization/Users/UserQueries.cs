using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Organization.Users;

// ── Read models ──

/// <summary>A role seen through a user's assignment of it.</summary>
public sealed record UserRoleDto(Guid Id, string Name, bool IsBuiltIn);

/// <summary>A group seen through a user's membership of it.</summary>
public sealed record UserGroupDto(Guid Id, string Name);

/// <summary>
/// A user as a caller reads it.
/// <para>
/// Roles and groups are join tables, so neither is a member here. Both are batched fields on the schema's <c>User</c>
/// type. So a list of users does not join twice per row to fill columns that most callers do not select.
/// </para>
/// </summary>
/// <param name="AwaitsIdentitySync">
/// True when Identity has not yet taken a role or status change. The tokens it issues still carry the person's access
/// as it was. The Portal renews the person's token when this clears.
/// </param>
public sealed record UserModel(
    Guid Id,
    string Name,
    string Email,
    string? Description,
    PrincipalStatus Status,
    IReadOnlyList<string> Tags,
    IReadOnlyList<EntityLinkDto> Links,
    bool AwaitsIdentitySync,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IUserReadStore
{
    Task<UserModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<UserModel>> ListAsync(ListUsersQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<UserModel>> ListPageAsync(
        ListUsersQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving a user per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, UserModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    Task<ILookup<Guid, UserRoleDto>> GetRolesForUsersAsync(
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default);

    Task<ILookup<Guid, UserGroupDto>> GetGroupsForUsersAsync(
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default);

    /// <summary>
    /// The permissions a user effectively holds: the union of their active roles' permissions, without duplicates. It
    /// is read directly and not through the aggregate, because it feeds token claims. There, a round trip per role on
    /// every sign-in would be on the hot path.
    /// </summary>
    Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>The ids of the groups the user belongs to. Ownership reach is checked against these.</summary>
    Task<IReadOnlyList<Guid>> GetGroupIdsAsync(Guid userId, CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.OrganizationUsersRead)]
public sealed record GetUserByIdQuery(Guid Id) : IQuery<GetUserByIdQuery, UserModel?>;

internal sealed class GetUserByIdQueryHandler(IUserReadStore store)
    : IRequestHandler<GetUserByIdQuery, ValueTask<UserModel?>>
{
    public async ValueTask<UserModel?> Handle(GetUserByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.OrganizationUsersRead)]
public sealed record ListUsersQuery(
    string? Search = null,
    string? Status = null,
    Guid? GroupId = null,
    Guid? RoleId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize)
    : IQuery<ListUsersQuery, PagedResult<UserModel>>;

internal sealed class ListUsersQueryHandler(IUserReadStore store)
    : IRequestHandler<ListUsersQuery, ValueTask<PagedResult<UserModel>>>
{
    public async ValueTask<PagedResult<UserModel>> Handle(
        ListUsersQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListUsersQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.OrganizationUsersRead)]
public sealed record ListUsersPageQuery(ListUsersQuery Filter, PagingArguments Paging)
    : IQuery<ListUsersPageQuery, Page<UserModel>>;

internal sealed class ListUsersPageQueryHandler(IUserReadStore store)
    : IRequestHandler<ListUsersPageQuery, ValueTask<Page<UserModel>>>
{
    public async ValueTask<Page<UserModel>> Handle(
        ListUsersPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// The permissions a principal effectively holds: the union of their roles' permissions. This is the first of the
/// three authorization layers. It answers "may they do this class of thing", never "may they touch this particular
/// entity".
/// </summary>
[RequiresPermission(PermissionNames.OrganizationUsersRead)]
public sealed record GetUserPermissionsQuery(Guid Id)
    : IQuery<GetUserPermissionsQuery, IReadOnlyList<string>>;

internal sealed class GetUserPermissionsQueryHandler(IUserReadStore store)
    : IRequestHandler<GetUserPermissionsQuery, ValueTask<IReadOnlyList<string>>>
{
    public async ValueTask<IReadOnlyList<string>> Handle(
        GetUserPermissionsQuery request,
        CancellationToken cancellationToken) =>
        await store.GetEffectivePermissionsAsync(request.Id, cancellationToken);
}
