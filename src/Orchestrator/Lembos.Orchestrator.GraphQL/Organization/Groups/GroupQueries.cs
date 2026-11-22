using DispatchR;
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
}
