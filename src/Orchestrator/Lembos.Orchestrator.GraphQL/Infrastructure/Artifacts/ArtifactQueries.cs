using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Common;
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
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<ArtifactModel>> GetArtifactsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        Guid? componentId = null,
        string? status = null,
        string? repository = null,
        IReadOnlyList<Guid>? ownerIds = null,
        string? search = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListArtifactsQuery, PagedResult<ArtifactModel>>(
            new ListArtifactsQuery(componentId, status, repository, page, pageSize, OwnerIds: ownerIds, Search: search),
            cancellationToken);

        return result.ToSegment();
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
