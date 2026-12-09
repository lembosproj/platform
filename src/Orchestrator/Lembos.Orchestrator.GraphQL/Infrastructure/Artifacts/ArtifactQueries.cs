using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;

[QueryType]
public static partial class ArtifactQueries
{
    [Operation<GetArtifactByIdQuery>]
    public static async Task<ArtifactModel?> GetArtifactAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetArtifactByIdQuery, ArtifactModel?>(
            new GetArtifactByIdQuery(id), cancellationToken);

    [Operation<ListArtifactsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ArtifactModel>> GetArtifactsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        Guid? componentId = null,
        [AcceptedValues(typeof(ListArtifactsFilter), nameof(ListArtifactsFilter.Status))] string? status = null,
        string? repository = null,
        IReadOnlyList<Guid>? ownerIds = null,
        string? search = null)
    {
        var page = await mediator.SendAsync<ListArtifactsQuery, Page<ArtifactModel>>(
            new ListArtifactsQuery(
                new ListArtifactsFilter(componentId, status, repository, OwnerIds: ownerIds, Search: search),
                paging),
            cancellationToken);

        return new PageConnection<ArtifactModel>(page);
    }

    /// <summary>
    /// The artifacts of one component that may be deployed: signed, not quarantined, still fetchable. A release picks
    /// from these.
    /// </summary>
    [Operation<ListDeployableArtifactsQuery>]
    public static async Task<IReadOnlyList<ArtifactModel>> GetDeployableArtifactsAsync(
        Guid componentId,
        IMediator mediator,
        CancellationToken cancellationToken,
        int limit = 50) =>
        await mediator.SendAsync<ListDeployableArtifactsQuery, IReadOnlyList<ArtifactModel>>(
            new ListDeployableArtifactsQuery(componentId, limit), cancellationToken);
}
