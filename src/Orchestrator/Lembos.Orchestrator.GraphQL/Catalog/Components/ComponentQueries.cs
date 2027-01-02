using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Components;

[QueryType]
public static partial class ComponentQueries
{
    [Operation<GetComponentByIdQuery>]
    public static async Task<ComponentModel?> GetComponentAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentByIdQuery, ComponentModel?>(
            new GetComponentByIdQuery(id), cancellationToken);

    /// <summary>
    /// One component by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetComponentByNameQuery>]
    public static async Task<ComponentModel?> GetComponentByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentByNameQuery, ComponentModel?>(
            new GetComponentByNameQuery(name), cancellationToken);

    [Operation<ListComponentsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ComponentModel>> GetComponentsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListComponentsFilter), nameof(ListComponentsFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListComponentsFilter), nameof(ListComponentsFilter.Lifecycle))] string? lifecycle = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        Guid? parentComponentId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListComponentsQuery, Page<ComponentModel>>(
            new ListComponentsQuery(
                new ListComponentsFilter(
                    search, status, lifecycle, softwareSystemId, blueprintId, parentComponentId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ComponentModel>(page);
    }
}
