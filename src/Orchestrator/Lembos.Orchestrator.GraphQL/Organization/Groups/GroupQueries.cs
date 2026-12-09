using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Groups;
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
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<GroupModel>> GetGroupsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListGroupsFilter), nameof(ListGroupsFilter.Status))] string? status = null,
        Guid? parentGroupId = null,
        Guid? memberUserId = null)
    {
        var page = await mediator.SendAsync<ListGroupsQuery, Page<GroupModel>>(
            new ListGroupsQuery(new ListGroupsFilter(search, status, parentGroupId, memberUserId), paging),
            cancellationToken);

        return new PageConnection<GroupModel>(page);
    }
}
