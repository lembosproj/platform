using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Common;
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

    /// <summary>
    /// One software system by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetSoftwareSystemByNameQuery>]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByNameQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByNameQuery(name), cancellationToken);

    [Operation<ListSoftwareSystemsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<SoftwareSystemModel>> GetSoftwareSystemsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListSoftwareSystemsFilter), nameof(ListSoftwareSystemsFilter.Status))] string? status = null,
        Guid? businessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListSoftwareSystemsQuery, Page<SoftwareSystemModel>>(
            new ListSoftwareSystemsQuery(
                new ListSoftwareSystemsFilter(search, status, businessDomainId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<SoftwareSystemModel>(page);
    }
}
