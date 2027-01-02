using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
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

    /// <summary>
    /// One environment by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetEnvironmentByNameQuery>]
    public static async Task<EnvironmentModel?> GetEnvironmentByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentByNameQuery, EnvironmentModel?>(
            new GetEnvironmentByNameQuery(name), cancellationToken);

    [Operation<ListEnvironmentsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<EnvironmentModel>> GetEnvironmentsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListEnvironmentsFilter), nameof(ListEnvironmentsFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListEnvironmentsFilter), nameof(ListEnvironmentsFilter.Type))] string? type = null,
        string? stage = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListEnvironmentsQuery, Page<EnvironmentModel>>(
            new ListEnvironmentsQuery(
                new ListEnvironmentsFilter(search, status, type, stage, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<EnvironmentModel>(page);
    }
}
