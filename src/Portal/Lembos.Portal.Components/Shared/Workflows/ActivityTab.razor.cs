using System.Globalization;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// A kind of work that the Activity rows can be narrowed to, and the workflow types that belong to it.
/// </summary>
/// <param name="Key">What the address names it by.</param>
public sealed record ActivityKind(string Key, string Label, IReadOnlyList<WorkflowType> Types);

public partial class ActivityTab : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid SubjectId { get; set; }

    [Parameter] public string Title { get; set; } = "Activity";


    /// <summary>The kinds the rows can be narrowed to, besides the default.</summary>
    [Parameter] public IReadOnlyList<ActivityKind> Kinds { get; set; } = [];

    /// <summary>What the rows show when no kind is picked, and what that is called.</summary>
    [Parameter] public string DefaultLabel { get; set; } = "Any";

    /// <summary>The types the rows show when no kind is picked. An empty list means every type.</summary>
    [Parameter] public IReadOnlyList<WorkflowType> DefaultTypes { get; set; } = [];

    /// <summary>Shown where nothing has happened yet.</summary>
    [Parameter] public string Empty { get; set; } = "Nothing has happened here yet.";

    /// <summary>
    /// Increased each time the page hears that something about its subject changed. The rows and the details are then
    /// read again.
    /// </summary>
    [Parameter] public int Revision { get; set; }

    /// <summary>Raised once an action was taken in the details, so the page can read again what it draws.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>
    /// What the subject's page starts from its Activity tab, at the end of the head. For example, a component's New
    /// release.
    /// </summary>
    [Parameter] public RenderFragment? HeadActions { get; set; }

    /// <summary>How many rows a page holds.</summary>
    internal const int PageSize = 25;

    private IReadOnlyList<IActivityRowFields>? _rows;
    private int? _total;
    private PageLinks _links = PageLinks.None;
    private IActivityCountsFields? _counts;

    /// <summary>
    /// Each apply and preview on the page, paired with its other half, by the row's id. Empty where none is on the
    /// page, and where the pairs cannot be read. The rows still show without them.
    /// </summary>
    private IReadOnlyDictionary<Guid, IPreviewComparisonFields> _compared = NoneCompared;

    private static readonly IReadOnlyDictionary<Guid, IPreviewComparisonFields> NoneCompared =
        new Dictionary<Guid, IPreviewComparisonFields>();

    private string? _error;

    // What the address says.
    private Guid? _workflow;
    private int? _attempt;
    private string? _group;
    private string? _step;
    private string? _type;
    private string? _status;
    private PageInView _page = PageInView.First;

    /// <summary>What the rows were last read for, so a read is not repeated for nothing.</summary>
    private (Guid Subject, string? Type, string? Status, PageInView Page, int Revision, string? Search)? _readFor;

    private Guid? OpenWorkflow => _workflow;

    private readonly SheetSlideIn _slideIn = new();

    private bool Narrows => _type is not null || _status is not null || _search is not null;

    /// <summary>Words in a row's title. The server reads the newest work for it (<c>ListActivityQuery.Search</c>).</summary>
    private string? _search;

    /// <summary>A new search starts at the first page, as a filter does.</summary>
    private async Task OnSearchChanged(string? text)
    {
        _search = string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        if (_page != PageInView.First)
        {
            ToPage(null);
            return;
        }

        await ReadIfAskedAsync();
    }

    private static readonly IReadOnlyList<(string Value, string Text)> StatusOptions =
    [
        .. new[]
        {
            AttemptStatus.Running, AttemptStatus.Succeeded, AttemptStatus.Failed, AttemptStatus.Rejected,
            AttemptStatus.Cancelled, AttemptStatus.Superseded
        }.Select(status => (status.ToString(), StatusPresentation.Label(status)))
    ];

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        _workflow = query.Get<Guid>(WorkflowLinks.WorkflowParam);
        _attempt = query.Get<int>(WorkflowLinks.AttemptParam);
        _group = query.Get(WorkflowLinks.GroupParam);
        _step = query.Get(WorkflowLinks.StepParam);
        _type = Kinds.Any(kind => kind.Key == query.Get(WorkflowLinks.TypeParam)) ? query.Get(WorkflowLinks.TypeParam) : null;
        _status = StatusOptions.Any(option => option.Value == query.Get(WorkflowLinks.StatusParam))
            ? query.Get(WorkflowLinks.StatusParam)
            : null;
        _page = PageInView.From(query);
        _slideIn.Saw(_workflow is not null);
    }

    protected override Task OnQueryParamsChangedAsync(QueryParamState query) => ReadIfAskedAsync();

    protected override Task OnParametersSetAsync() => ReadIfAskedAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (firstRender && RendererInfo.IsInteractive)
            _ = KeepTimeAsync(ComponentCancellationToken);
    }

    // ── The rows' times, kept current ──

    /// <summary>
    /// How often the rows are drawn again so that their times change. A row shows minutes, so every half minute keeps
    /// it current.
    /// </summary>
    private static readonly TimeSpan TimeKept = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Draws the rows again every <see cref="TimeKept"/>, so that "started just now" changes as the details beside the
    /// rows do. The rows are read again only when work changes, and a row that waits for a person may not change for
    /// minutes.
    /// </summary>
    private async Task KeepTimeAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeKept);

            while (await timer.WaitForNextTickAsync(ct))
                await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException)
        {
            // The tab went away.
        }
        catch
        {
            // The circuit went away first. Drawing into it throws, and nobody is reading.
        }
    }

    private async Task ReadIfAskedAsync()
    {
        var asked = (SubjectId, _type, _status, _page, Revision, _search);

        if (_readFor == asked)
            return;

        _readFor = asked;
        await ReadAsync();
    }

    private async Task ReadAsync()
    {
        var types = (_type is { } key ? Kinds.First(kind => kind.Key == key).Types : DefaultTypes)
            .Select(type => type.ToString())
            .ToList();

        var result = await Orchestrator.GetActivity.ExecuteAsync(
            SubjectId,
            types.Count == 0 ? null : types,
            _status is { } status ? [status] : null,
            _search,
            _page.FirstOf(PageSize),
            _page.After,
            _page.LastOf(PageSize),
            _page.Before,
            ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            _error = result.Errors[0].Message;
            return;
        }

        var activity = result.Data?.ActivityConnection;
        IReadOnlyList<IActivityRowFields> rows = [.. (activity?.Nodes ?? []).Cast<IActivityRowFields>()];
        var compared = await ComparedAsync(rows);

        _error = null;
        (_rows, _compared) = (rows, compared);
        _total = activity?.TotalCount ?? 0;
        _links = PageLinks.From(activity?.PageInfo, _total.Value, PageSize);
        _counts = result.Data?.ActivityCounts;
    }

    /// <summary>Each apply on the page beside the preview of its version, and each preview beside its apply.</summary>
    /// <remarks>
    /// Asked only for the rows that build or preview a version. No other work has a preview or an apply beside it.
    /// </remarks>
    private async Task<IReadOnlyDictionary<Guid, IPreviewComparisonFields>> ComparedAsync(IReadOnlyList<IActivityRowFields> rows)
    {
        List<Guid> ids = [.. rows.Where(row => row.VersionId is not null).Select(row => row.Id)];

        if (ids.Count == 0)
            return NoneCompared;

        var result = await Orchestrator.GetPreviewComparisons.ExecuteAsync(ids, ComponentCancellationToken);

        if (result.IsErrorResult() || result.Data is not { } data)
            return NoneCompared;

        Dictionary<Guid, IPreviewComparisonFields> compared = [];

        foreach (var comparison in data.PreviewComparisons ?? [])
        {
            compared[comparison.PreviewId] = comparison;
            compared[comparison.UpdateId] = comparison;
        }

        return compared;
    }

    private async Task ReloadAsync()
    {
        _error = null;
        await ReadAsync();
    }

    private async Task ActedAsync()
    {
        await ReadAsync();
        await OnChanged.InvokeAsync();
    }

    // ── Addresses ──

    /// <summary>
    /// A row's workflow, open on what the workflow picks: its latest attempt, and the group and step it points at.
    /// </summary>
    private string RowHref(Guid workflowId) =>
        Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            [WorkflowLinks.WorkflowParam] = workflowId,
            [WorkflowLinks.AttemptParam] = null,
            [WorkflowLinks.GroupParam] = null,
            [WorkflowLinks.StepParam] = null
        });

    private string BackHref =>
        Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            [WorkflowLinks.WorkflowParam] = null,
            [WorkflowLinks.AttemptParam] = null,
            [WorkflowLinks.GroupParam] = null,
            [WorkflowLinks.StepParam] = null
        });

    /// <summary>
    /// The tab's chip before the tab is opened: all of the subject's work, as the tab counts it. It is read again when
    /// the page's <paramref name="revision"/> moves, the one the page gives the tab.
    /// </summary>
    public static TabCounter Counter(IOrchestratorClient orchestrator, Guid subjectId, int revision) =>
        new(async cancellationToken =>
        {
            var result = await orchestrator.CountActivity.ExecuteAsync(subjectId, cancellationToken);
            return result.IsErrorResult() ? null : result.Data?.ActivityCounts?.Total;
        }, revision);

    /// <summary>Each kind with how many workflows it holds, once the server has counted them.</summary>
    internal IReadOnlyList<(string Value, string Text)> KindOptions =>
        [.. Kinds.Select(kind => (kind.Key, _counts is { } counts ? $"{kind.Label} ({CountOf(counts, kind)})" : kind.Label))];

    /// <summary>How many workflows a kind holds, as the server counted them.</summary>
    private static int CountOf(IActivityCountsFields counts, ActivityKind kind) =>
        counts.ByType.Cast<IActivityCountFields>().Where(count => kind.Types.Contains(count.Type)).Sum(count => count.Count);

    /// <summary>Picking a new kind starts again at the first page.</summary>
    private void NarrowToKind(string? kind) => Narrow(WorkflowLinks.TypeParam, kind);

    private void ClearFilters()
    {
        _search = null;

        var parameters = PageInView.ParamsOf(null);
        parameters[WorkflowLinks.TypeParam] = null;
        parameters[WorkflowLinks.StatusParam] = null;
        SetQueryParams(parameters);
    }

    private void NarrowToStatus(string? status) => Narrow(WorkflowLinks.StatusParam, status);

    /// <summary>A narrower filter starts again at the first page, which the old page's cursor does not name.</summary>
    private void Narrow(string key, string? value)
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[key] = value;
        SetQueryParams(parameters);
    }

    private void ToPage(PageLink? link) => SetQueryParams(PageInView.ParamsOf(link));

    /// <summary>
    /// A row's second line. It says who started the work and how, and when. Then it says what the work says of itself:
    /// where a release goes in, a drain's deadline, where it failed, or how long it took. Last, it says which attempt
    /// this is.
    /// </summary>
    internal static string Meta(IActivityRowFields row)
    {
        var who = row.StartedBy is IActorFields actor ? actor.Name ?? "somebody no longer here" : "the platform";
        var parts = new List<string>
        {
            $"{WorkflowPresentation.StartedVerb(row.Type, row.VersionId is not null)} {who}",
            row.EndedAt is null && row.WaitingOn is null ? $"started {RelativeTime.Ago(row.CreatedAt)}" : RelativeTime.Ago(row.CreatedAt)
        };

        if (row.Type == WorkflowType.Release && row.Slots.Count > 0)
            parts.Add($"into {string.Join(", ", row.Slots)}");

        if (row.WaitingOn?.Report is IAwaitEmptyReportFields { Deadline: { } deadline })
            parts.Add($"deadline {WorkflowPresentation.When(deadline)}");

        if (row.KeepsSlot is { } keeps)
            parts.Add(keeps ? "keeps the slot once it is empty" : "ends in the slot's teardown");

        if (row.Failure is IFailedStepFields failed)
            parts.Add($"failed at {failed.Label.ToLowerInvariant()}{(failed.Error is { Length: > 0 } error ? $": {error}" : null)}");
        else if (row.EndedAt is not null && WorkflowPresentation.Took(row.CreatedAt, row.EndedAt, DateTimeOffset.UtcNow) is { Length: > 0 } took)
            parts.Add($"took {took}");

        if (row.Attempt > 1)
            parts.Add($"attempt {row.Attempt.ToString(CultureInfo.InvariantCulture)}");

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// What a wait reports, beside the counts: how many placements a drain still waits for, or what a queue holds.
    /// </summary>
    internal static string? Facts(IActivityRowFields row) => row.WaitingOn?.Report switch
    {
        IAwaitEmptyReportFields { Standing: 1 } => "1 placement left",
        IAwaitEmptyReportFields { Standing: > 1 } empty => $"{empty.Standing.ToString(CultureInfo.InvariantCulture)} placements left",
        IAwaitQueueReportFields { Ahead: > 0 } queue => $"{queue.Ahead.ToString(CultureInfo.InvariantCulture)} ahead",
        _ => null
    };
}
