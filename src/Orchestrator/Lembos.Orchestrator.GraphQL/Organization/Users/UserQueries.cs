using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Common;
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
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<UserModel>> GetUsersAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        Guid? groupId = null,
        Guid? roleId = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListUsersQuery, PagedResult<UserModel>>(
            new ListUsersQuery(search, status, groupId, roleId, page, pageSize),
            cancellationToken);

        return result.ToSegment();
    }
}
