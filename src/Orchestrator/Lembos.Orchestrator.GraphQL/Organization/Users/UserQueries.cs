using DispatchR;
using GreenDonut.Data;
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
    [GraphQLDeprecated(
        "Use usersConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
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

    /// <summary>The same rows as <c>users</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListUsersPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<UserModel>> GetUsersConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        Guid? groupId = null,
        Guid? roleId = null)
    {
        var page = await mediator.SendAsync<ListUsersPageQuery, Page<UserModel>>(
            new ListUsersPageQuery(new ListUsersQuery(search, status, groupId, roleId), paging),
            cancellationToken);

        return new PageConnection<UserModel>(page);
    }
}
