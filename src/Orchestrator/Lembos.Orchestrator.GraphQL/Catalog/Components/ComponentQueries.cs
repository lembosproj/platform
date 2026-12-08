using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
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

    [Operation<GetComponentByNameQuery>]
    public static async Task<ComponentModel?> GetComponentByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentByNameQuery, ComponentModel?>(
            new GetComponentByNameQuery(name), cancellationToken);

    [Operation<ListComponentsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use componentsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<ComponentModel>> GetComponentsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? lifecycle = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        Guid? parentComponentId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListComponentsQuery, PagedResult<ComponentModel>>(
            new ListComponentsQuery(
                search, status, lifecycle, softwareSystemId, blueprintId, parentComponentId, page, pageSize, ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>components</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListComponentsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ComponentModel>> GetComponentsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? lifecycle = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        Guid? parentComponentId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListComponentsPageQuery, Page<ComponentModel>>(
            new ListComponentsPageQuery(
                new ListComponentsQuery(
                    search, status, lifecycle, softwareSystemId, blueprintId, parentComponentId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ComponentModel>(page);
    }
}
