using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Groups;

[QueryType]
public static partial class GroupQueries
{
    [Operation<GetGroupByIdQuery>]
    public static async Task<GroupModel?> GetGroupAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetGroupByIdQuery, GroupModel?>(new GetGroupByIdQuery(id), cancellationToken);

    [Operation<ListGroupsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use groupsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<GroupModel>> GetGroupsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        Guid? parentGroupId = null,
        Guid? memberUserId = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListGroupsQuery, PagedResult<GroupModel>>(
            new ListGroupsQuery(search, status, parentGroupId, memberUserId, page, pageSize),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>groups</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListGroupsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<GroupModel>> GetGroupsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        Guid? parentGroupId = null,
        Guid? memberUserId = null)
    {
        var page = await mediator.SendAsync<ListGroupsPageQuery, Page<GroupModel>>(
            new ListGroupsPageQuery(new ListGroupsQuery(search, status, parentGroupId, memberUserId), paging),
            cancellationToken);

        return new PageConnection<GroupModel>(page);
    }
}
