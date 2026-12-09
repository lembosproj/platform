using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Roles;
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
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<RoleModel>> GetRolesAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListRolesFilter), nameof(ListRolesFilter.Status))] string? status = null,
        bool? isBuiltIn = null)
    {
        var page = await mediator.SendAsync<ListRolesQuery, Page<RoleModel>>(
            new ListRolesQuery(new ListRolesFilter(search, status, isBuiltIn), paging),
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
