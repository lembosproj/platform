using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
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
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<WorkflowSummaryDto>> GetActivityAsync(
        PagingArguments paging,
        Guid subjectId,
        IMediator mediator,
        CancellationToken cancellationToken,
        [AcceptedValues(typeof(ListActivityFilter), nameof(ListActivityFilter.Types))] IReadOnlyList<string>? types = null,
        [AcceptedValues(typeof(ListActivityFilter), nameof(ListActivityFilter.Statuses))] IReadOnlyList<string>? statuses = null,
        string? search = null)
    {
        var page = await mediator.SendAsync<ListActivityQuery, Page<WorkflowSummaryDto>>(
            new ListActivityQuery(new ListActivityFilter(subjectId, types, statuses, Search: search), paging),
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
