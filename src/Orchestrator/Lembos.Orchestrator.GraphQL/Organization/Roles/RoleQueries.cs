using DispatchR;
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

    [Operation<ListPermissionsQuery>]
    public static async Task<IReadOnlyList<PermissionModel>> GetPermissionsAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPermissionsQuery, IReadOnlyList<PermissionModel>>(
            new ListPermissionsQuery(), cancellationToken);
}
