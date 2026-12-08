using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Organization.Roles;

// ── Read models ──

/// <summary>One member of the closed permission set, split into its parts for grouping.</summary>
public sealed record PermissionModel(string Value, string Scope, string Resource, string Action);

/// <summary>
/// A role as a caller reads it.
/// <para>
/// <see cref="Permissions"/> is a member of this record. It is a converted column on the role's own row and is bounded
/// by the closed permission set, so it arrives with the entity. A count is a resolver over it, not a stored field.
/// </para>
/// </summary>
/// <param name="AwaitsIdentitySync">
/// True when Identity has not yet taken a change to what the role grants. Its holders' tokens still carry the role as
/// it was. Never true for a built-in role, because both services seed it.
/// </param>
public sealed record RoleModel(
    Guid Id,
    string Name,
    string? Description,
    bool IsBuiltIn,
    RoleStatus Status,
    IReadOnlyList<string> Permissions,
    bool AwaitsIdentitySync,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IRoleReadStore
{
    Task<RoleModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<RoleModel>> ListAsync(ListRolesQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<RoleModel>> ListPageAsync(
        ListRolesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving a role per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, RoleModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.OrganizationRolesRead)]
public sealed record GetRoleByIdQuery(Guid Id) : IQuery<GetRoleByIdQuery, RoleModel?>;

internal sealed class GetRoleByIdQueryHandler(IRoleReadStore store)
    : IRequestHandler<GetRoleByIdQuery, ValueTask<RoleModel?>>
{
    public async ValueTask<RoleModel?> Handle(GetRoleByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.OrganizationRolesRead)]
public sealed record ListRolesQuery(
    string? Search = null,
    string? Status = null,
    bool? IsBuiltIn = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize)
    : IQuery<ListRolesQuery, PagedResult<RoleModel>>;

internal sealed class ListRolesQueryHandler(IRoleReadStore store)
    : IRequestHandler<ListRolesQuery, ValueTask<PagedResult<RoleModel>>>
{
    public async ValueTask<PagedResult<RoleModel>> Handle(
        ListRolesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListRolesQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.OrganizationRolesRead)]
public sealed record ListRolesPageQuery(ListRolesQuery Filter, PagingArguments Paging)
    : IQuery<ListRolesPageQuery, Page<RoleModel>>;

internal sealed class ListRolesPageQueryHandler(IRoleReadStore store)
    : IRequestHandler<ListRolesPageQuery, ValueTask<Page<RoleModel>>>
{
    public async ValueTask<Page<RoleModel>> Handle(
        ListRolesPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// Every permission a role may grant, grouped by scope. This is the public catalog, without the internal permissions
/// that only the platform's own machines hold.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationRolesRead)]
public sealed record ListPermissionsQuery
    : IQuery<ListPermissionsQuery, IReadOnlyList<PermissionModel>>;

/// <summary>
/// The permission vocabulary comes from the closed set in code, not from the database. There is no
/// table to read: a permission exists because something checks it, so the code is the only source that
/// can be right.
/// </summary>
internal sealed class ListPermissionsQueryHandler
    : IRequestHandler<ListPermissionsQuery, ValueTask<IReadOnlyList<PermissionModel>>>
{
    public ValueTask<IReadOnlyList<PermissionModel>> Handle(
        ListPermissionsQuery request,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<PermissionModel> permissions =
        [
            .. Permission.GetPublic()
                .OrderBy(permission => permission.Scope, StringComparer.Ordinal)
                .ThenBy(permission => permission.Resource, StringComparer.Ordinal)
                .ThenBy(permission => permission.Action, StringComparer.Ordinal)
                .Select(permission => new PermissionModel(
                    permission.ToString(), permission.Scope, permission.Resource, permission.Action))
        ];

        return ValueTask.FromResult(permissions);
    }
}
