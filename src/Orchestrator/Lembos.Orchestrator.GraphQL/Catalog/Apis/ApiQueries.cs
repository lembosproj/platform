using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <remarks>
/// Flat root fields rather than a <c>catalog</c> namespace object. GraphQL runs only top-level mutation fields one
/// after another, so nested mutations would run at the same time. Queries take the same shape, and the Module
/// reaches the schema as a <c>@tag</c>.
/// </remarks>
[QueryType]
public static partial class ApiQueries
{
    [Operation<GetApiByIdQuery>]
    public static async Task<ApiModel?> GetApiAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByIdQuery, ApiModel?>(new GetApiByIdQuery(id), cancellationToken);

    /// <summary>
    /// One Api by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetApiByNameQuery>]
    public static async Task<ApiModel?> GetApiByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByNameQuery, ApiModel?>(new GetApiByNameQuery(name), cancellationToken);

    /// <summary>Every Api matching the filters, ordered by namespace and then name.</summary>
    [Operation<ListApisQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ApiModel>> GetApisAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListApisFilter), nameof(ListApisFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListApisFilter), nameof(ListApisFilter.Type))] string? type = null,
        [AcceptedValues(typeof(ListApisFilter), nameof(ListApisFilter.Lifecycle))] string? lifecycle = null,
        Guid? softwareSystemId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListApisQuery, Page<ApiModel>>(
            new ListApisQuery(
                new ListApisFilter(search, status, type, lifecycle, softwareSystemId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ApiModel>(page);
    }
}
