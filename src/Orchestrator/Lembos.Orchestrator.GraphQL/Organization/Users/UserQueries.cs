using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Users;

[QueryType]
public static partial class UserQueries
{
    [Operation<GetUserByIdQuery>]
    public static async Task<UserModel?> GetUserAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUserByIdQuery, UserModel?>(new GetUserByIdQuery(id), cancellationToken);

    [Operation<ListUsersQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<UserModel>> GetUsersAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListUsersFilter), nameof(ListUsersFilter.Status))] string? status = null,
        Guid? groupId = null,
        Guid? roleId = null)
    {
        var page = await mediator.SendAsync<ListUsersQuery, Page<UserModel>>(
            new ListUsersQuery(new ListUsersFilter(search, status, groupId, roleId), paging),
            cancellationToken);

        return new PageConnection<UserModel>(page);
    }
}
