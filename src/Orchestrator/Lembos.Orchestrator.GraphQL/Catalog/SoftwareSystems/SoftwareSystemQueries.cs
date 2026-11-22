using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

[QueryType]
public static partial class SoftwareSystemQueries
{
    [Operation<GetSoftwareSystemByIdQuery>]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByIdQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByIdQuery(id), cancellationToken);

    [Operation<GetSoftwareSystemByNameQuery>]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByNameQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByNameQuery(name), cancellationToken);

    [Operation<ListSoftwareSystemsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<SoftwareSystemModel>> GetSoftwareSystemsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        Guid? businessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListSoftwareSystemsQuery, PagedResult<SoftwareSystemModel>>(
            new ListSoftwareSystemsQuery(search, status, businessDomainId, page, pageSize, ownerIds),
            cancellationToken);

        return result.ToSegment();
    }
}
