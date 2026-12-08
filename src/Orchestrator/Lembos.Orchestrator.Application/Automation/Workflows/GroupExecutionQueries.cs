using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// One group execution as a list shows it: what it did, where and for whom, and its status. It is a row in the work at
/// an instance, in a build's deploys, or in the work that is failing in somebody's subjects.
/// </summary>
/// <param name="SubjectName">
/// The component's or resource's name, or the environment's name for one of its levels.
/// </param>
/// <param name="Level">
/// What it worked on: a component's or resource's placement, or an environment's foundation or slot.
/// </param>
/// <param name="Error">What the step that failed said, where one failed.</param>
public sealed record GroupExecutionSummaryDto(
    Guid Id,
    Guid WorkflowId,
    WorkflowType WorkflowType,
    int Attempt,
    string GroupKey,
    string SubjectType,
    Guid SubjectId,
    string? SubjectName,
    Guid? InstanceId,
    Guid? EnvironmentId,
    string? EnvironmentName,
    string? SlotName,
    InstanceType? Level,
    StepStatus Status,
    DateTimeOffset? ReachedAt,
    DateTimeOffset? EndedAt,
    string? Error);

/// <summary>
/// The workflow a group execution belongs to: its attempt and group in it, and the workflow's subject.
/// </summary>
public sealed record GroupExecutionWorkflowDto(Guid Id, Guid WorkflowId, int Attempt, string GroupKey, string SubjectType, Guid SubjectId);

/// <summary>
/// One group execution of a drift check: its workflow, the placement it checked, and when it was made and ended.
/// </summary>
public sealed record DriftCheckExecutionDto(
    Guid WorkflowId,
    Guid GroupExecutionId,
    Guid InstanceId,
    DateTimeOffset MadeAt,
    DateTimeOffset? EndedAt);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IGroupExecutionReadStore
{
    /// <summary>
    /// These group executions as a list shows them, keyed by id: the ones that a deployment or a state lock names.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetSummariesAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>The newest work at each of <paramref name="instanceIds"/> that has any, keyed by instance.</summary>
    Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetLatestAtAsync(
        IReadOnlyList<Guid> instanceIds,
        CancellationToken ct = default);

    /// <summary>
    /// The work that failed at an instance that <paramref name="ownerIds"/> own, where no work has ended there since. A
    /// failure followed by a success at the same instance is history, not a problem. Newest first.
    /// </summary>
    Task<IReadOnlyList<GroupExecutionSummaryDto>> ListFailingAsync(
        IReadOnlyList<Guid> ownerIds,
        int take,
        CancellationToken ct = default);

    /// <summary>The deploys that carried the build <paramref name="artifactId"/>, newest first.</summary>
    Task<PagedResult<GroupExecutionSummaryDto>> ListCarryingAsync(
        Guid artifactId,
        int page,
        int pageSize,
        CancellationToken ct = default);

    /// <summary>The same deploys, a keyset page at a time (ADR009).</summary>
    Task<Page<GroupExecutionSummaryDto>> ListCarryingPageAsync(
        Guid artifactId,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// The group executions with a running step that nothing has written to since <paramref name="quietSince"/>. The
    /// liveness sweep asks Temporal about these. Only groups whose steps the worker runs are listed.
    /// </summary>
    Task<IReadOnlyList<QuietGroupExecutionDto>> ListQuietAsync(
        DateTimeOffset quietSince, int take, CancellationToken ct = default);

    /// <summary>
    /// The steps that kept a transcript, ended before <paramref name="cutoff"/> and have not had it removed, oldest
    /// first.
    /// </summary>
    Task<IReadOnlyList<StepExecutionKeyDto>> ListTranscriptsEndedBeforeAsync(
        DateTimeOffset cutoff,
        int take,
        CancellationToken ct = default);

    /// <summary>
    /// The workflow that each of <paramref name="ids"/> belongs to, keyed by id, whatever type of group it is — a
    /// preview's and a drift check's too. An audit entry about a group execution links to this workflow.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, GroupExecutionWorkflowDto>> GetWorkflowsOfAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// Every group execution of a drift check, at <paramref name="instanceIds"/>, or at every placement where none are
    /// given. Drift check retention decides from these which to keep.
    /// </summary>
    Task<IReadOnlyList<DriftCheckExecutionDto>> ListDriftCheckExecutionsAsync(
        IReadOnlyCollection<Guid>? instanceIds,
        CancellationToken ct = default);

    /// <summary>
    /// What the deployment made by each of <paramref name="groupExecutionIds"/> published, keyed by group execution,
    /// where it made one.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>> GetOutputsMadeByAsync(
        IReadOnlyList<Guid> groupExecutionIds,
        CancellationToken ct = default);
}

/// <summary>
/// The newest work at each instance asked for. A page shows it as the work that last changed the placement or level.
/// Batched, so a field per instance costs one query.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListLatestGroupExecutionsAtQuery(IReadOnlyList<Guid> InstanceIds)
    : IQuery<ListLatestGroupExecutionsAtQuery, IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>>;

internal sealed class ListLatestGroupExecutionsAtQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListLatestGroupExecutionsAtQuery, ValueTask<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> Handle(
        ListLatestGroupExecutionsAtQuery request,
        CancellationToken cancellationToken) =>
        await store.GetLatestAtAsync(request.InstanceIds, cancellationToken);
}

/// <summary>
/// The work that is failing in what <paramref name="OwnerIds"/> own: the last work at each of their instances, where
/// that work failed. The home page shows it as "failing in yours".
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListFailingGroupExecutionsQuery(IReadOnlyList<Guid> OwnerIds, int Take = Paging.DefaultPageSize)
    : IQuery<ListFailingGroupExecutionsQuery, IReadOnlyList<GroupExecutionSummaryDto>>;

internal sealed class ListFailingGroupExecutionsQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListFailingGroupExecutionsQuery, ValueTask<IReadOnlyList<GroupExecutionSummaryDto>>>
{
    public async ValueTask<IReadOnlyList<GroupExecutionSummaryDto>> Handle(
        ListFailingGroupExecutionsQuery request,
        CancellationToken cancellationToken) =>
        request.OwnerIds.Count == 0
            ? []
            : await store.ListFailingAsync(request.OwnerIds, Math.Clamp(request.Take, 1, Paging.DefaultPageSize), cancellationToken);
}

/// <summary>The deploys that carried a build, newest first — a build's Rollouts tab.</summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListGroupExecutionsDeployingArtifactQuery(Guid ArtifactId, int Page = 1, int PageSize = Paging.DefaultPageSize)
    : IQuery<ListGroupExecutionsDeployingArtifactQuery, PagedResult<GroupExecutionSummaryDto>>;

internal sealed class ListGroupExecutionsDeployingArtifactQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListGroupExecutionsDeployingArtifactQuery, ValueTask<PagedResult<GroupExecutionSummaryDto>>>
{
    public async ValueTask<PagedResult<GroupExecutionSummaryDto>> Handle(
        ListGroupExecutionsDeployingArtifactQuery request,
        CancellationToken cancellationToken) =>
        await store.ListCarryingAsync(
            request.ArtifactId, Math.Max(request.Page, 1), Math.Clamp(request.PageSize, 1, Paging.DefaultPageSize),
            cancellationToken);
}

/// <summary>The deploys of <see cref="ListGroupExecutionsDeployingArtifactQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListGroupExecutionsDeployingArtifactPageQuery(
    ListGroupExecutionsDeployingArtifactQuery Filter,
    PagingArguments Paging)
    : IQuery<ListGroupExecutionsDeployingArtifactPageQuery, Page<GroupExecutionSummaryDto>>;

internal sealed class ListGroupExecutionsDeployingArtifactPageQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListGroupExecutionsDeployingArtifactPageQuery, ValueTask<Page<GroupExecutionSummaryDto>>>
{
    public async ValueTask<Page<GroupExecutionSummaryDto>> Handle(
        ListGroupExecutionsDeployingArtifactPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListCarryingPageAsync(request.Filter.ArtifactId, request.Paging, cancellationToken);
}

/// <summary>A group execution that has gone quiet while a step of it runs.</summary>
/// <param name="IsStopping">Whether a person asked it to stop, so a lost workflow ends it cancelled rather than
/// failed.</param>
/// <param name="ConcurrencyToken">
/// Its token when listed, so <see cref="SettleQuietGroupExecutionCommand"/> refuses it once it has changed since.
/// </param>
public sealed record QuietGroupExecutionDto(
    Guid Id,
    Guid WorkflowId,
    int Attempt,
    string GroupKey,
    StepGroupType GroupType,
    bool IsStopping,
    long ConcurrencyToken);

/// <summary>A step execution, as a sweep names it: its group execution and its key.</summary>
public sealed record StepExecutionKeyDto(Guid GroupExecutionId, string StepKey);

/// <summary>
/// The group executions that have gone quiet while a step runs. The liveness sweep asks Temporal about them (ADR012).
/// </summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record ListQuietGroupExecutionsQuery(DateTimeOffset QuietSince, int Take = Paging.DefaultPageSize)
    : IQuery<ListQuietGroupExecutionsQuery, IReadOnlyList<QuietGroupExecutionDto>>;

internal sealed class ListQuietGroupExecutionsQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListQuietGroupExecutionsQuery, ValueTask<IReadOnlyList<QuietGroupExecutionDto>>>
{
    public async ValueTask<IReadOnlyList<QuietGroupExecutionDto>> Handle(
        ListQuietGroupExecutionsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListQuietAsync(
            request.QuietSince, Math.Clamp(request.Take, 1, Paging.DefaultPageSize), cancellationToken);
}

/// <summary>
/// The step executions whose transcripts are past the retention age, oldest first. The Worker's sweep removes these
/// transcripts.
/// </summary>
/// <remarks>
/// The age is the Orchestrator's own setting rather than the caller's, so asking cannot shorten it. Empty where
/// retention is off.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.Transcripts)]
public sealed record ListStepTranscriptsPastRetentionQuery(int Take = Paging.DefaultPageSize)
    : IQuery<ListStepTranscriptsPastRetentionQuery, IReadOnlyList<StepExecutionKeyDto>>;

internal sealed class ListStepTranscriptsPastRetentionQueryHandler(
    IGroupExecutionReadStore store,
    TranscriptRetention retention,
    TimeProvider clock)
    : IRequestHandler<ListStepTranscriptsPastRetentionQuery, ValueTask<IReadOnlyList<StepExecutionKeyDto>>>
{
    public async ValueTask<IReadOnlyList<StepExecutionKeyDto>> Handle(
        ListStepTranscriptsPastRetentionQuery request,
        CancellationToken cancellationToken)
    {
        if (!retention.IsEnabled)
            return [];

        // Narrowed in SQL by when the step ended; whether each is due is the aggregate's answer, asked again by the
        // command that removes it.
        return await store.ListTranscriptsEndedBeforeAsync(
            Retention.Cutoff(retention.KeptFor, clock.GetUtcNow()),
            Math.Clamp(request.Take, 1, Paging.DefaultPageSize),
            cancellationToken);
    }
}

/// <summary>One output a deployment published.</summary>
/// <param name="Json">
/// Its value as JSON. Null where the tool marked it sensitive, because a sensitive value is never sent this way.
/// </param>
public sealed record OutputValueDto(string Name, string? Json, bool Sensitive);

/// <summary>
/// What the deployment made by each group execution published: a step sheet's outputs. Batched, so a field per group
/// execution costs one query.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListOutputsMadeByQuery(IReadOnlyList<Guid> GroupExecutionIds)
    : IQuery<ListOutputsMadeByQuery, IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>>;

internal sealed class ListOutputsMadeByQueryHandler(IGroupExecutionReadStore store)
    : IRequestHandler<ListOutputsMadeByQuery, ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>> Handle(
        ListOutputsMadeByQuery request,
        CancellationToken cancellationToken) =>
        await store.GetOutputsMadeByAsync(request.GroupExecutionIds, cancellationToken);
}
