using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

[QueryType]
public static partial class WorkflowQueries
{
    [Operation<GetWorkflowAttemptQuery>]
    public static async Task<WorkflowDto?> GetWorkflowAttemptAsync(
        Guid workflowId,
        int attempt,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkflowAttemptQuery, WorkflowDto?>(
            new GetWorkflowAttemptQuery(workflowId, attempt), cancellationToken);

    [Operation<GetWorkflowQuery>]
    public static async Task<WorkflowDto?> GetWorkflowAsync(
        Guid id,
        int? attempt,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id, attempt), cancellationToken);

    [PortalOnly]
    [Operation<GetRemovedWorkflowQuery>]
    public static async Task<RemovedWorkflowDto?> GetRemovedWorkflowAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetRemovedWorkflowQuery, RemovedWorkflowDto?>(new GetRemovedWorkflowQuery(id), cancellationToken);

    [Operation<ListActivityQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use activityConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<WorkflowSummaryDto>> GetActivityAsync(
        Guid subjectId,
        IMediator mediator,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? types = null,
        IReadOnlyList<string>? statuses = null,
        int? skip = null,
        int? take = null,
        string? search = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListActivityQuery, PagedResult<WorkflowSummaryDto>>(
            new ListActivityQuery(subjectId, types, statuses, page, pageSize, search), cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>activity</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListActivityPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<WorkflowSummaryDto>> GetActivityConnectionAsync(
        PagingArguments paging,
        Guid subjectId,
        IMediator mediator,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? types = null,
        IReadOnlyList<string>? statuses = null,
        string? search = null)
    {
        var page = await mediator.SendAsync<ListActivityPageQuery, Page<WorkflowSummaryDto>>(
            new ListActivityPageQuery(new ListActivityQuery(subjectId, types, statuses, Search: search), paging),
            cancellationToken);

        return new PageConnection<WorkflowSummaryDto>(page);
    }

    [PortalOnly]
    [Operation<CountActivityQuery>]
    public static async Task<ActivityCountsDto> GetActivityCountsAsync(
        Guid subjectId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CountActivityQuery, ActivityCountsDto>(new CountActivityQuery(subjectId), cancellationToken);

    /// <summary>
    /// Each preview and update pair once, even when both of its workflows were named.
    /// </summary>
    [PortalOnly]
    [Operation<ListPreviewComparisonsQuery>]
    public static async Task<IReadOnlyList<PreviewComparisonDto>> GetPreviewComparisonsAsync(
        IReadOnlyList<Guid> workflowIds,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        [
            .. (await mediator.SendAsync<ListPreviewComparisonsQuery, IReadOnlyDictionary<Guid, PreviewComparisonDto>>(
                    new ListPreviewComparisonsQuery(workflowIds), cancellationToken))
                .Values
                .DistinctBy(comparison => (comparison.PreviewId, comparison.UpdateId))
        ];

    [Operation<GetDrainWorkflowQuery>]
    public static async Task<WorkflowDto?> GetDrainWorkflowAsync(
        Guid id,
        int? attempt,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetDrainWorkflowQuery, WorkflowDto?>(new GetDrainWorkflowQuery(id, attempt), cancellationToken);

    [Operation<GetInstanceInputsQuery>]
    public static async Task<InstanceInputsModel> GetInstanceInputsAsync(
        Guid groupExecutionId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceInputsQuery, InstanceInputsModel>(
            new GetInstanceInputsQuery(groupExecutionId), cancellationToken);
}
