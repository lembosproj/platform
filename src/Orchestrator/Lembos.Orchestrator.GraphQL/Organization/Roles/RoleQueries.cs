using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Roles;

[QueryType]
public static partial class RoleQueries
{
    [Operation<GetRoleByIdQuery>]
    public static async Task<RoleModel?> GetRoleAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetRoleByIdQuery, RoleModel?>(new GetRoleByIdQuery(id), cancellationToken);

    [Operation<ListRolesQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use rolesConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<RoleModel>> GetRolesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        bool? isBuiltIn = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListRolesQuery, PagedResult<RoleModel>>(
            new ListRolesQuery(search, status, isBuiltIn, page, pageSize),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>roles</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListRolesPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<RoleModel>> GetRolesConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        bool? isBuiltIn = null)
    {
        var page = await mediator.SendAsync<ListRolesPageQuery, Page<RoleModel>>(
            new ListRolesPageQuery(new ListRolesQuery(search, status, isBuiltIn), paging),
            cancellationToken);

        return new PageConnection<RoleModel>(page);
    }

    [Operation<ListPermissionsQuery>]
    public static async Task<IReadOnlyList<PermissionModel>> GetPermissionsAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPermissionsQuery, IReadOnlyList<PermissionModel>>(
            new ListPermissionsQuery(), cancellationToken);
}
