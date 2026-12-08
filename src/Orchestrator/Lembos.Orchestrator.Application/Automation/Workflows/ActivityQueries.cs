using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── Read models ──

/// <summary>
/// One workflow as a list of work shows it: what it is called, who started it, its status, and what it plans to
/// change. It is a row of a subject's Activity.
/// </summary>
/// <param name="Status">Its latest attempt's status.</param>
/// <param name="Attempt">Its latest attempt's number.</param>
/// <param name="EndedAt">When its latest attempt ended; null while it runs.</param>
/// <param name="StartedBy">Who asked for it, or published what made it; null where the platform started it.</param>
/// <param name="Changes">
/// What its latest attempt plans to change; null until something planned, and for work that never plans. For a release
/// listed in an environment's Activity, only what it changes there.
/// </param>
/// <param name="WaitingOn">
/// Its first step that waits. In an environment's Activity, only a step in that environment. Null where no step waits.
/// </param>
/// <param name="VersionId">The environment version it builds or previews; null for any other work.</param>
/// <param name="VersionTag">
/// The tag of the version it builds, previews or releases: an environment version's, or a spec version's. Null for work
/// that carries no version.
/// </param>
/// <param name="CanRetry">Whether a retry would be accepted now, as the workflow's own <c>canRetry</c> says.</param>
/// <param name="Failure">
/// Where its latest attempt failed. Null where nothing failed, or where the failure is not in the environment that the
/// list is read for.
/// </param>
/// <param name="Slots">
/// The slots it works in, in the order its groups are laid out; in an environment's Activity, only that environment's.
/// </param>
/// <param name="KeepsSlot">For a drain, whether the slot is kept once it is empty; null for any other work.</param>
/// <param name="Answer">
/// What a check or a reading found, once it has ended. Null for other work, and while it runs.
/// </param>
/// <param name="Abandoned">Who gave a release up, when and why; null for any other work, and while nobody has.</param>
public sealed record WorkflowSummaryDto(
    Guid Id,
    WorkflowType Type,
    string Title,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus Status,
    int Attempt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EndedAt,
    ActorDto? StartedBy,
    ChangeCountsDto? Changes,
    WaitingStepDto? WaitingOn,
    Guid? VersionId,
    string? VersionTag,
    bool CanRetry,
    FailedStepDto? Failure,
    IReadOnlyList<string> Slots,
    bool? KeepsSlot,
    WorkflowAnswerDto? Answer = null,
    AbandonmentDto? Abandoned = null);

/// <summary>
/// How much work about a subject there is, of each type. A list's filters show these counts as the number of rows each
/// would leave.
/// </summary>
/// <param name="Total">Every workflow listed, whatever its type.</param>
public sealed record ActivityCountsDto(int Total, IReadOnlyList<ActivityCountDto> ByType);

public sealed record ActivityCountDto(WorkflowType Type, int Count);

/// <summary>
/// A draft version's preview set beside the update that published the same version: what each planned at each level,
/// and whether they agree (ADR012).
/// </summary>
/// <param name="Matches">
/// Whether the update planned what the preview did at every level; null while either has a level still to plan.
/// </param>
public sealed record PreviewComparisonDto(Guid PreviewId, Guid UpdateId, bool? Matches, IReadOnlyList<LevelComparisonDto> Levels);

/// <summary>What a preview and an update planned at one level.</summary>
/// <param name="SlotName">The slot; null for the foundation.</param>
/// <param name="Preview">What the preview planned there; null where it did not plan there, or has not yet.</param>
/// <param name="Update">What the update planned there; null where it did not plan there, or has not yet.</param>
/// <param name="Matches">
/// Whether the two agree there: resource by resource where both named every change, by their counts otherwise. Null
/// while either still has to plan there.
/// </param>
/// <param name="Differences">
/// The resources on which the two would take different actions, where both named every change. Empty where they agree,
/// or where they could only be compared by their counts.
/// </param>
/// <param name="ByResource">
/// Whether the two were compared resource by resource, because both named every change there. Otherwise they were
/// compared by their counts, which can agree where the resources do not. False while either still has to plan there.
/// </param>
public sealed record LevelComparisonDto(
    InstanceType Level,
    string? SlotName,
    ChangeCountsDto? Preview,
    ChangeCountsDto? Update,
    bool? Matches,
    IReadOnlyList<ChangeDifferenceDto> Differences,
    bool ByResource);

/// <summary>One resource on which a preview and an update would take different actions.</summary>
/// <param name="Preview">What the preview would have done to it; null where it would not have touched it.</param>
/// <param name="Update">What the update does to it; null where it does not touch it.</param>
public sealed record ChangeDifferenceDto(string Address, ChangeAction? Preview, ChangeAction? Update);

// ── Queries ──

/// <summary>
/// One attempt of a workflow — the one asked for, or else the latest — read in full. The workflow can be work at
/// instances, a check or a reading. Null where the workflow or the attempt does not exist, and for a check or a reading
/// whose subject the reader may not read.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetWorkflowQuery(Guid Id, int? Attempt = null) : IQuery<GetWorkflowQuery, WorkflowDto?>;

internal sealed class GetWorkflowQueryHandler(
    IWorkflowReader workflows,
    WorkflowDetailReader details,
    ActivitySubjectResolver subjects) : IRequestHandler<GetWorkflowQuery, ValueTask<WorkflowDto?>>
{
    public async ValueTask<WorkflowDto?> Handle(GetWorkflowQuery request, CancellationToken cancellationToken) =>
        await workflows.GetAsync(request.Id, cancellationToken) is { } workflow && subjects.MayRead(workflow)
            ? await details.ReadAsync(workflow, request.Attempt, cancellationToken)
            : null;
}

/// <summary>
/// The work about a subject, newest first, with a row per workflow. An environment, a resource or a component lists its
/// work at instances. An execution target and a credential list their checks. A blueprint lists the checks of its
/// versions and the readings of their sources. Each lists its own work only: a component's releases are not an
/// environment's, though they deploy there.
/// </summary>
/// <param name="SubjectId">
/// An environment's, a resource's, a component's, a target's, a credential's, a blueprint's or a build's id.
/// </param>
/// <param name="Types">Only these <c>WorkflowType</c>s; none for all.</param>
/// <param name="Statuses">Only work whose latest attempt has one of these <c>AttemptStatus</c>es; none for any.</param>
/// <param name="Search">
/// Words in a row's title. A title is worked out as the row is read (<see cref="WorkflowDetailReader"/>), not stored, so
/// a search reads the newest <see cref="ListActivityQueryHandler.Searched"/> workflows and matches their titles.
/// </param>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListActivityQuery(
    Guid SubjectId,
    IReadOnlyList<string>? Types = null,
    IReadOnlyList<string>? Statuses = null,
    int Page = 1,
    int PageSize = Paging.DefaultPageSize,
    string? Search = null) : IQuery<ListActivityQuery, PagedResult<WorkflowSummaryDto>>;

internal sealed class ListActivityQueryHandler(
    IWorkflowReader workflows,
    WorkflowDetailReader details,
    ActivitySubjectResolver subjects) : IRequestHandler<ListActivityQuery, ValueTask<PagedResult<WorkflowSummaryDto>>>
{
    public async ValueTask<PagedResult<WorkflowSummaryDto>> Handle(ListActivityQuery request, CancellationToken cancellationToken)
    {
        var (types, statuses) = Parse(request);
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, Paging.MaxPageSize);

        if (types.Count == 0)
            return new PagedResult<WorkflowSummaryDto>([], page, pageSize, 0);

        var filter = await subjects.FilterOfAsync(request.SubjectId, types, statuses, cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var matches = await SearchAsync(workflows, details, filter, request.Search.Trim(), cancellationToken);

            return new PagedResult<WorkflowSummaryDto>(
                [.. matches.Skip((page - 1) * pageSize).Take(pageSize)], page, pageSize, matches.Count);
        }

        var (found, total) = await workflows.PageAsync(filter, (page - 1) * pageSize, pageSize, cancellationToken);
        List<WorkflowSummaryDto> rows = [];

        foreach (var workflow in found)
        {
            if (await details.SummarizeAsync(workflow, cancellationToken) is { } row)
                rows.Add(row);
        }

        return new PagedResult<WorkflowSummaryDto>(rows, page, pageSize, total);
    }

    /// <summary>The types and statuses the request names, the types narrowed to those an Activity tab lists.</summary>
    internal static (IReadOnlyList<WorkflowType> Types, IReadOnlyList<AttemptStatus> Statuses) Parse(
        ListActivityQuery request)
    {
        var listed = ActivitySubjectResolver.Listed;
        var asked = (request.Types ?? []).Select(type => RequestMapping.ToEnum<WorkflowType>(type, "types")).ToList();
        IReadOnlyList<WorkflowType> types = asked.Count > 0 ? [.. asked.Intersect(listed)] : listed;
        IReadOnlyList<AttemptStatus> statuses =
            [.. (request.Statuses ?? []).Select(status => RequestMapping.ToEnum<AttemptStatus>(status, "statuses"))];

        return (types, statuses);
    }

    /// <summary>How many of the newest workflows a search reads. A subject's work past these is older than a reader
    /// searches for, and reading every title of a long history would make each keystroke a long wait.</summary>
    internal const int Searched = 500;

    /// <summary>
    /// The newest <see cref="Searched"/> workflows whose titles hold <paramref name="term"/>, newest first.
    /// </summary>
    internal static async Task<List<WorkflowSummaryDto>> SearchAsync(
        IWorkflowReader workflows,
        WorkflowDetailReader details,
        WorkflowFilter filter,
        string term,
        CancellationToken cancellationToken)
    {
        var (found, _) = await workflows.PageAsync(filter, 0, Searched, cancellationToken);
        List<WorkflowSummaryDto> matches = [];

        foreach (var workflow in found)
        {
            if (await details.SummarizeAsync(workflow, cancellationToken) is { } row
                && row.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(row);
            }
        }

        return matches;
    }
}

/// <summary>The work of <see cref="ListActivityQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListActivityPageQuery(ListActivityQuery Filter, PagingArguments Paging)
    : IQuery<ListActivityPageQuery, Page<WorkflowSummaryDto>>;

internal sealed class ListActivityPageQueryHandler(
    IWorkflowReadStore store,
    IWorkflowReader workflows,
    WorkflowDetailReader details,
    ActivitySubjectResolver subjects) : IRequestHandler<ListActivityPageQuery, ValueTask<Page<WorkflowSummaryDto>>>
{
    public async ValueTask<Page<WorkflowSummaryDto>> Handle(
        ListActivityPageQuery request,
        CancellationToken cancellationToken)
    {
        var (types, statuses) = ListActivityQueryHandler.Parse(request.Filter);

        if (types.Count == 0)
            return Page<WorkflowSummaryDto>.Empty;

        var filter = await subjects.FilterOfAsync(request.Filter.SubjectId, types, statuses, cancellationToken);

        // A title is worked out as a row is read, so a search pages the rows it matched, in memory.
        if (!string.IsNullOrWhiteSpace(request.Filter.Search))
        {
            var matches = await ListActivityQueryHandler.SearchAsync(
                workflows, details, filter, request.Filter.Search.Trim(), cancellationToken);

            return matches.ToKeysetPage(
                row => new NewestFirst(row.CreatedAt, row.Id), NewestFirst.Order, request.Paging);
        }

        var page = await store.PageAsync(filter, request.Paging, cancellationToken);
        Dictionary<Guid, WorkflowSummaryDto> rows = [];

        foreach (var workflow in page)
        {
            if (await details.SummarizeAsync(workflow, cancellationToken) is { } row)
                rows[workflow.Id] = row;
        }

        return page.MapItems(request.Paging, workflow => rows.GetValueOrDefault(workflow.Id));
    }

    private sealed record NewestFirst(DateTimeOffset CreatedAt, Guid Id)
    {
        /// <summary>As the store orders workflows: newest first, then by id where two began together.</summary>
        public static readonly IComparer<NewestFirst> Order = Comparer<NewestFirst>.Create((left, right) =>
            right.CreatedAt.CompareTo(left.CreatedAt) is var byTime and not 0 ? byTime : right.Id.CompareTo(left.Id));
    }
}

/// <summary>Pages the workflows an Activity list shows (ADR009).</summary>
public interface IWorkflowReadStore
{
    /// <summary>
    /// The workflows <paramref name="filter"/> matches, a keyset page at a time: newest first, ending on the id. Each
    /// comes whole, with its groups and attempts, as <see cref="IWorkflowReader"/> gives it.
    /// </summary>
    Task<Page<Workflow>> PageAsync(WorkflowFilter filter, PagingArguments paging, CancellationToken ct = default);
}

/// <summary>
/// How much work about a subject there is, of each type that its Activity lists. It matches work as
/// <see cref="ListActivityQuery"/> does with no filter: the subject's own work only.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record CountActivityQuery(Guid SubjectId) : IQuery<CountActivityQuery, ActivityCountsDto>;

internal sealed class CountActivityQueryHandler(IWorkflowReader workflows, ActivitySubjectResolver subjects)
    : IRequestHandler<CountActivityQuery, ValueTask<ActivityCountsDto>>
{
    public async ValueTask<ActivityCountsDto> Handle(CountActivityQuery request, CancellationToken cancellationToken)
    {
        var listed = ActivitySubjectResolver.Listed;
        var counted = await workflows.CountByTypeAsync(
            await subjects.FilterOfAsync(request.SubjectId, listed, [], cancellationToken),
            cancellationToken);

        return new ActivityCountsDto(
            counted.Values.Sum(),
            [.. listed.Select(type => new ActivityCountDto(type, counted.GetValueOrDefault(type)))]);
    }
}

/// <summary>
/// For each workflow named, its preview set beside its update. For a version's provision, the preview is the newest
/// preview of that version made before it. For a preview, the update is the provision that built the version it
/// previewed. Workflows with no such pair are left out. At most 50 are read, which is one page of a list of work.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListPreviewComparisonsQuery(IReadOnlyList<Guid> WorkflowIds)
    : IQuery<ListPreviewComparisonsQuery, IReadOnlyDictionary<Guid, PreviewComparisonDto>>;

internal sealed class ListPreviewComparisonsQueryHandler(IWorkflowReader workflows, IGroupExecutionReader executions)
    : IRequestHandler<ListPreviewComparisonsQuery, ValueTask<IReadOnlyDictionary<Guid, PreviewComparisonDto>>>
{
    private const int MaxRead = 50;

    public async ValueTask<IReadOnlyDictionary<Guid, PreviewComparisonDto>> Handle(
        ListPreviewComparisonsQuery request,
        CancellationToken cancellationToken)
    {
        Dictionary<Guid, PreviewComparisonDto> compared = [];

        foreach (var id in request.WorkflowIds.Distinct().Take(MaxRead))
        {
            if (await PairOfAsync(id, cancellationToken) is not var (preview, update))
                continue;

            compared[id] = await CompareAsync(preview, update, cancellationToken);
        }

        return compared;
    }

    private async ValueTask<(DraftVersionPreviewWorkflow Preview, ProvisionWorkflow Update)?> PairOfAsync(Guid id, CancellationToken ct)
    {
        switch (await workflows.GetAsync(id, ct))
        {
            case ProvisionWorkflow { BuildsVersion: { } version } update:
                var previews = await workflows.ListForVersionAsync(WorkflowType.DraftVersionPreview, update.Subject, version, ct);
                return previews.OfType<DraftVersionPreviewWorkflow>().FirstOrDefault(preview => preview.CreatedAt <= update.CreatedAt)
                    is { } before
                    ? (before, update)
                    : null;

            case DraftVersionPreviewWorkflow preview:
                var updates = await workflows.ListForVersionAsync(WorkflowType.Provision, preview.Subject, preview.DraftVersionRef, ct);
                return updates.OfType<ProvisionWorkflow>().FirstOrDefault(update => update.BuildsVersion == preview.DraftVersionRef)
                    is { } built
                    ? (preview, built)
                    : null;

            default:
                return null;
        }
    }

    private async ValueTask<PreviewComparisonDto> CompareAsync(
        DraftVersionPreviewWorkflow preview,
        ProvisionWorkflow update,
        CancellationToken ct)
    {
        var previewed = await PlannedAsync(preview, ct);
        var updated = await PlannedAsync(update, ct);

        // A level the preview left out is one the draft did not change; it agrees where the update changes nothing there.
        // A level passed over unchanged planned nothing, which agrees with a plan of no changes.
        List<LevelComparisonDto> levels = [];

        // In the order they build: the foundation, then its slots.
        foreach (var level in previewed.Keys.Union(updated.Keys)
                     .OrderBy(level => level.Level == InstanceType.Foundation ? 0 : 1)
                     .ThenBy(level => level.SlotName, StringComparer.Ordinal))
        {
            var inPreview = previewed.GetValueOrDefault(level);
            var inUpdate = updated.GetValueOrDefault(level);

            // A side with no group at this level acts on nothing there; a side that did not name every change has no list.
            var previewList = inPreview is null ? [] : inPreview.ListedOrNone;
            var updateList = inUpdate is null ? [] : inUpdate.ListedOrNone;
            IReadOnlyList<ChangeDifferenceDto> differences = [];
            bool? matches;
            var byResource = false;

            if (inPreview is { HasPassed: false } || inUpdate is { HasPassed: false })
            {
                matches = null;
            }
            else if (previewList is not null && updateList is not null)
            {
                differences = LevelPlan.Differences(previewList, updateList);
                matches = differences.Count == 0;
                byResource = true;
            }
            else
            {
                matches = (inPreview?.ChangesOrNone ?? LevelPlan.None).Matches(inUpdate?.ChangesOrNone ?? LevelPlan.None);
            }

            levels.Add(new LevelComparisonDto(
                level.Level, level.SlotName, ChangeCountsDto.From(inPreview?.Changes), ChangeCountsDto.From(inUpdate?.Changes),
                matches, differences, byResource));
        }

        bool? all = levels.Any(level => level.Matches is false) ? false
            : levels.Any(level => level.Matches is null) ? null
            : true;

        return new PreviewComparisonDto(preview.Id, update.Id, all, levels);
    }

    /// <summary>
    /// What a workflow's latest attempt planned at each level: whether its plan passed (planned, or passed over
    /// unchanged), and what it planned.
    /// </summary>
    private async ValueTask<Dictionary<(InstanceType Level, string? SlotName), LevelPlan>> PlannedAsync(
        InstanceWorkflow workflow,
        CancellationToken ct)
    {
        var ran = workflow.LatestAttempt is { } latest
            ? await executions.ListForAttemptAsync(workflow.Id, latest.Sequence, ct)
            : [];

        Dictionary<(InstanceType, string?), LevelPlan> planned = [];

        foreach (var group in workflow.InstanceStepGroups)
        {
            var execution = ran.FirstOrDefault(each => each.GroupKey == group.Key);

            // The foundation's slot is only whose values it uses, which a preview and an update may pick differently.
            var key = (group.Level, group.Level == InstanceType.Foundation ? null : group.SlotName);

            var plan = execution?.FindStep(group.PlanningStep);

            planned[key] = new LevelPlan(
                plan is { HasPassed: true },
                ChangeCounts.Of(execution?.Steps ?? []),
                plan?.Report switch
                {
                    PlanReport { Changes: { } listed, Omitted: 0 } => listed,
                    DiffReport { Changes: { } listed, Omitted: 0 } => listed,
                    _ => null
                },
                Planned: plan?.Report is PlanReport or DiffReport);
        }

        return planned;
    }

    /// <summary>What one level planned: whether its plan passed, and what it would change.</summary>
    /// <param name="Listed">Every change it named; null where it did not name every one.</param>
    /// <param name="Planned">Whether its plan ran, rather than the level being passed over unchanged.</param>
    private sealed record LevelPlan(bool HasPassed, ChangeCounts? Changes, IReadOnlyList<PlannedChange>? Listed, bool Planned)
    {
        public static readonly ChangeCounts None = new(0, 0, 0, IsComplete: true);

        /// <summary>A level passed over unchanged planned nothing, which reads as no changes.</summary>
        public ChangeCounts ChangesOrNone => Changes ?? None;

        /// <summary>
        /// Every change it named, and none for a level passed over unchanged. Null where it did not name every one.
        /// </summary>
        public IReadOnlyList<PlannedChange>? ListedOrNone => Planned ? Listed : [];

        /// <summary>The resources on which two lists take different actions, by address.</summary>
        public static IReadOnlyList<ChangeDifferenceDto> Differences(
            IReadOnlyList<PlannedChange> preview,
            IReadOnlyList<PlannedChange> update)
        {
            var before = preview.ToDictionary(change => change.Address, change => change.Action, StringComparer.Ordinal);
            var after = update.ToDictionary(change => change.Address, change => change.Action, StringComparer.Ordinal);

            return
            [
                .. before.Keys.Union(after.Keys, StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(address => new ChangeDifferenceDto(
                        address,
                        before.TryGetValue(address, out var was) ? was : null,
                        after.TryGetValue(address, out var now) ? now : null))
                    .Where(difference => difference.Preview != difference.Update)
            ];
        }
    }
}
