using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

[QueryType]
public static partial class WorkloadInstanceQueries
{
    [Operation<GetWorkloadInstanceByIdQuery>]
    public static async Task<WorkloadInstanceModel?> GetWorkloadInstanceAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkloadInstanceByIdQuery, WorkloadInstanceModel?>(
            new GetWorkloadInstanceByIdQuery(id), cancellationToken);

    /// <summary>
    /// The placements whose current deployment runs a build now. A quarantine uses it to show which slots still run
    /// what it stops.
    /// </summary>
    [Operation<ListPlacementsRunningArtifactQuery>]
    public static async Task<IReadOnlyList<WorkloadInstanceModel>> GetPlacementsRunningArtifactAsync(
        Guid artifactId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPlacementsRunningArtifactQuery, IReadOnlyList<WorkloadInstanceModel>>(
            new ListPlacementsRunningArtifactQuery(artifactId), cancellationToken);

    [Operation<ListWorkloadInstancesQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use workloadInstancesConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<WorkloadInstanceModel>> GetWorkloadInstancesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? type = null,
        Guid? subjectId = null,
        Guid? environmentId = null,
        string? lifecycle = null,
        string? health = null,
        bool? driftedOnly = null,
        string? slotName = null,
        IReadOnlyList<Guid>? ownerIds = null,
        string? search = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListWorkloadInstancesQuery, PagedResult<WorkloadInstanceModel>>(
            new ListWorkloadInstancesQuery(
                type, subjectId, environmentId, lifecycle, health, driftedOnly, page, pageSize, slotName, OwnerIds: ownerIds,
                Search: search),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>workloadInstances</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListWorkloadInstancesPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<WorkloadInstanceModel>> GetWorkloadInstancesConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? type = null,
        Guid? subjectId = null,
        Guid? environmentId = null,
        string? lifecycle = null,
        string? health = null,
        bool? driftedOnly = null,
        string? slotName = null,
        IReadOnlyList<Guid>? ownerIds = null,
        string? search = null)
    {
        var page = await mediator.SendAsync<ListWorkloadInstancesPageQuery, Page<WorkloadInstanceModel>>(
            new ListWorkloadInstancesPageQuery(
                new ListWorkloadInstancesQuery(
                    type, subjectId, environmentId, lifecycle, health, driftedOnly, SlotName: slotName,
                    OwnerIds: ownerIds, Search: search),
                paging),
            cancellationToken);

        return new PageConnection<WorkloadInstanceModel>(page);
    }

    /// <summary>
    /// Instances where what is running differs from what was intended. This is the reconciler's work list.
    /// </summary>
    [PortalOnly]
    [Operation<ListDriftedWorkloadInstancesQuery>]
    public static async Task<IReadOnlyList<WorkloadInstanceModel>> GetDriftedWorkloadInstancesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        IReadOnlyList<Guid>? ownerIds = null) =>
        await mediator.SendAsync<ListDriftedWorkloadInstancesQuery, IReadOnlyList<WorkloadInstanceModel>>(
            new ListDriftedWorkloadInstancesQuery(ownerIds), cancellationToken);

    /// <summary>
    /// Placements deployed in slots that their environment is draining. The owner of each must move it out, and nothing
    /// new is released there until it has left.
    /// </summary>
    [Operation<ListPlacementsInDrainingSlotsQuery>]
    public static async Task<IReadOnlyList<WorkloadInstanceModel>> GetPlacementsInDrainingSlotsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        IReadOnlyList<Guid>? ownerIds = null) =>
        await mediator.SendAsync<ListPlacementsInDrainingSlotsQuery, IReadOnlyList<WorkloadInstanceModel>>(
            new ListPlacementsInDrainingSlotsQuery(ownerIds), cancellationToken);
}
