using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Environments;

[QueryType]
public static partial class EnvironmentQueries
{
    [Operation<GetEnvironmentByIdQuery>]
    public static async Task<EnvironmentModel?> GetEnvironmentAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentByIdQuery, EnvironmentModel?>(
            new GetEnvironmentByIdQuery(id), cancellationToken);

    /// <summary>What publishing a version would change, compared with the version in force.</summary>
    /// <remarks>
    /// A root field rather than a field on <c>EnvironmentVersion</c>, because it compares a pair: this version and the
    /// one in force.
    /// </remarks>
    [Operation<AnalyseEnvironmentVersionImpactQuery>]
    public static async Task<EnvironmentImpactModel> GetEnvironmentVersionImpactAsync(
        Guid environmentId,
        Guid versionId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<AnalyseEnvironmentVersionImpactQuery, EnvironmentImpactModel>(
            new AnalyseEnvironmentVersionImpactQuery(environmentId, versionId), cancellationToken);

    /// <summary>
    /// What every level of an environment version comes to, the foundation and then each slot. Inputs and outputs are
    /// resolved as a provision would resolve them. Null when the version names no blueprint.
    /// </summary>
    [Operation<GetEnvironmentVersionResolutionQuery>]
    public static async Task<EnvironmentVersionResolutionDto?> GetEnvironmentVersionResolutionAsync(
        Guid environmentId,
        Guid versionId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentVersionResolutionQuery, EnvironmentVersionResolutionDto?>(
            new GetEnvironmentVersionResolutionQuery(environmentId, versionId), cancellationToken);

    /// <summary>
    /// What emptying one slot takes: each occupant and what moving it off needs, and the release graph nodes that stop
    /// being reachable.
    /// </summary>
    /// <remarks>
    /// Answers for any declared slot, not only a draining one, so the cost can be read before the decision. An
    /// environment version may stop declaring a slot only once this plan is empty.
    /// </remarks>
    [Operation<GetSlotDrainPlanQuery>]
    public static async Task<SlotDrainPlanModel> GetSlotDrainPlanAsync(
        Guid environmentId,
        string slotName,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSlotDrainPlanQuery, SlotDrainPlanModel>(
            new GetSlotDrainPlanQuery(environmentId, slotName), cancellationToken);

    /// <summary>Every stage the platform knows, in promotion order, with the other spellings of each.</summary>
    [Operation<ListEnvironmentStagesQuery>]
    public static async Task<IReadOnlyList<EnvironmentStageModel>> GetEnvironmentStagesAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListEnvironmentStagesQuery, IReadOnlyList<EnvironmentStageModel>>(
            new ListEnvironmentStagesQuery(), cancellationToken);

    [Operation<GetEnvironmentByNameQuery>]
    public static async Task<EnvironmentModel?> GetEnvironmentByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentByNameQuery, EnvironmentModel?>(
            new GetEnvironmentByNameQuery(name), cancellationToken);

    [Operation<ListEnvironmentsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use environmentsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<EnvironmentModel>> GetEnvironmentsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? type = null,
        string? stage = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListEnvironmentsQuery, PagedResult<EnvironmentModel>>(
            new ListEnvironmentsQuery(search, status, type, stage, page, pageSize, ownerIds), cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>environments</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListEnvironmentsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<EnvironmentModel>> GetEnvironmentsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? type = null,
        string? stage = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListEnvironmentsPageQuery, Page<EnvironmentModel>>(
            new ListEnvironmentsPageQuery(
                new ListEnvironmentsQuery(search, status, type, stage, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<EnvironmentModel>(page);
    }
}
