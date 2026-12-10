using Lembos.Components.Layout;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What a probe page's fetch is asked, and what it answers.
/// </summary>
/// <remarks>
/// A parameter rather than a service, so a test can hold the one its page uses without registering anything —
/// the renderer's container is closed once the context has been built.
/// <para>
/// Answers are immediate unless <see cref="Hold"/> is set, in which case the fetch waits on it: that is how a
/// test sees the page while a request is still in flight.
/// </para>
/// </remarks>
public sealed class Probe<T>
{
    /// <summary>What every fetch so far was asked, in order.</summary>
    public List<FetchRequest> Requests { get; } = [];

    public Func<FetchRequest, (string? Error, T? Result)> Answer { get; set; } = _ => (null, default);

    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Held, the detail page's read beside its entity waits on it.</summary>
    public TaskCompletionSource? RelatedHold { get; set; }

    public List<string> DialogsOpened { get; } = [];

    public int EntityLoads { get; set; }

    internal async Task<(string?, T?)> FetchAsync(FetchRequest request)
    {
        Requests.Add(request);

        if (Hold is { } hold)
            await hold.Task;

        return Answer(request);
    }
}

/// <summary>One fetch, as the page described it at the moment it sent it.</summary>
public sealed record FetchRequest(Guid Id, string? Search, PageInView Page, string? Status);

/// <summary>A list page with nothing of its own: one facet, its rows as list items, and the pager under them.</summary>
public sealed class ProbeListPage : EntityListPageBase<string>
{
    public const string StatusFacet = "status";

    [Parameter, EditorRequired] public Probe<PagedItems<string>> Probe { get; set; } = null!;

    protected override EntityType Type => EntityTypes.Roles;

    protected override IReadOnlyList<string> Facets => [StatusFacet];

    protected override Task<(string? Error, PagedItems<string>? Results)> FetchAsync(CancellationToken cancellation) =>
        Probe.FetchAsync(new FetchRequest(Guid.Empty, Search, PageInView, Facet(StatusFacet)));

    /// <summary>What the page passes to its connection field.</summary>
    public (int? First, string? After, int? Last, string? Before) Arguments => (First, After, Last, Before);

    public void Filter(string? status) => SetFacet(StatusFacet, status);

    public void Searching(string? text) => OnSearchChanged(text);

    public void GoToPage(PageLink link) => OnPageChanged(link);

    public void ClearAll() => ClearFilters();

    public const string CreateDialog = "new";

    /// <summary>A dialog whose outcome is a filter, the way a custom date range's is.</summary>
    public const string PickDialog = "pick";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>
        {
            [CreateDialog] = new(PermissionNames.OrganizationRolesManage, () =>
            {
                Probe.DialogsOpened.Add(CreateDialog);
                return Task.CompletedTask;
            }),
            [PickDialog] = new(PermissionNames.OrganizationRolesManage, () =>
            {
                Probe.DialogsOpened.Add(PickDialog);
                SetFacet(StatusFacet, "Archived");
                return Task.CompletedTask;
            })
        };

    public void Open(string key, string? subject = null) => OpenDialogByKey(key, subject);

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<RequestState>(0);
        builder.AddComponentParameter(1, nameof(RequestState.Busy), Busy);
        builder.AddComponentParameter(2, nameof(RequestState.Error), Error);
        builder.AddComponentParameter(3, nameof(RequestState.OnRetry), EventCallback.Factory.Create(this, Load));
        builder.AddComponentParameter(4, nameof(RequestState.IsEmpty), IsEmpty);
        builder.AddComponentParameter(5, nameof(RequestState.EmptyTitle), EmptyTitle);
        builder.AddComponentParameter(6, nameof(RequestState.ChildContent), (RenderFragment)(rows =>
        {
            foreach (var item in Page.Items)
            {
                rows.OpenElement(0, "li");
                rows.AddAttribute(1, "class", "row");
                rows.AddContent(2, item);
                rows.CloseElement();
            }

            rows.OpenComponent<CursorPager>(3);
            rows.AddComponentParameter(4, nameof(CursorPager.Links), Page.Pages);
            rows.AddComponentParameter(5, nameof(CursorPager.LinkClicked), EventCallback.Factory.Create<PageLink>(this, OnPageChanged));
            rows.CloseComponent();
        }));
        builder.CloseComponent();
    }
}

public sealed record ProbeEntity(string Name, ProbeAudit? Audit = null);

/// <summary>The audit stamp's version, under the name the generated read types give it.</summary>
public sealed record ProbeAudit(long ConcurrencyToken);

/// <summary>
/// A detail page with nothing of its own: three tabs, one dialog about the page and one about a row of it, and
/// its tab index on screen.
/// </summary>
public sealed class ProbeDetailPage : EntityDetailPageBase<ProbeEntity>
{
    public const string RenameDialog = "rename";
    public const string RemoveDialog = "remove";

    /// <summary>A dialog about a row of the read beside the entity, as a component's spec versions are.</summary>
    public const string RelatedDialog = "related";

    /// <summary>The rows the read beside the entity brings.</summary>
    public static readonly IReadOnlyList<string> RelatedRows = ["1.0.0"];

    private IReadOnlyList<string> _related = [];

    /// <summary>The rows the remove dialog may name.</summary>
    public static readonly IReadOnlyList<string> Rows = ["reader", "writer"];

    [Parameter, EditorRequired] public Probe<ProbeEntity> Probe { get; set; } = null!;

    protected override EntityType Type => EntityTypes.Roles;

    protected override IReadOnlyList<string> Tabs => [TabKeys.Overview, TabKeys.Permissions, TabKeys.Audit];

    protected override string? EntityName => Entity?.Name;

    protected override Task<(string? Error, ProbeEntity? Entity)> FetchAsync(CancellationToken cancellation) =>
        Probe.FetchAsync(new FetchRequest(Id, null, PageInView.First, null));

    protected override async Task OnEntityLoadedAsync()
    {
        Probe.EntityLoads++;

        if (Probe.RelatedHold is { } hold)
            await hold.Task;

        _related = RelatedRows;
    }

    /// <summary>Whether the page renders a tab that opens dialogs of its own.</summary>
    [Parameter] public bool WithTab { get; set; }

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>
        {
            [RenameDialog] = new(PermissionNames.OrganizationRolesManage, () =>
            {
                Probe.DialogsOpened.Add(RenameDialog);
                return Task.CompletedTask;
            }),
            [RemoveDialog] = new(PermissionNames.OrganizationRolesManage, () => ForSubject(Rows, row => row, row =>
            {
                Probe.DialogsOpened.Add($"{RemoveDialog}:{row}");
                return Task.CompletedTask;
            })),
            [RelatedDialog] = new(PermissionNames.OrganizationRolesManage, () => ForSubject(_related, row => row, row =>
            {
                Probe.DialogsOpened.Add($"{RelatedDialog}:{row}");
                return Task.CompletedTask;
            }))
        };

    public void SelectTab(int index) => OnTabChanged(index);

    public string HrefFor(string tab) => TabHref(tab);

    public Task Show<TDialog>(string title, MudBlazor.DialogParameters parameters) where TDialog : IComponent =>
        ShowDialogAsync<TDialog>(title, parameters);

    public Task Confirm(string consequence, Func<Task<MutationOutcome>> command) =>
        ConfirmAsync("Archive Maintainer?", "It stops being offered.", consequence, "Archive", "Archived.", command);

    public Task Act(Func<ProbeEntity, Task> open) => WithEntity(open);

    /// <summary>The shared rename sheet, with a command that builds its input the way a real page does.</summary>
    public Task Rename(Func<long?, Task<MutationOutcome>> send) =>
        RenameAsync(Entity!.Name, _ => send(Edited.ConcurrencyTokenOf(Id)));

    public Task RefreshQuietly() => RefreshQuietlyAsync();

    public EntityAction ArchiveOrRestoreFor(bool archived) => ArchiveOrRestore(archived, "catalog:components:archive");

    /// <summary>Entities named "Built-in" take no commands, the way a built-in role does.</summary>
    protected override bool CanAct(ProbeEntity entity) => entity.Name != "Built-in";

    public void Open(string key, string? subject = null) => OpenDialogByKey(key, subject);

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<RequestState>(0);
        builder.AddComponentParameter(1, nameof(RequestState.Busy), Busy);
        builder.AddComponentParameter(2, nameof(RequestState.Error), Error);
        builder.AddComponentParameter(3, nameof(RequestState.OnRetry), EventCallback.Factory.Create(this, Load));
        builder.AddComponentParameter(4, nameof(RequestState.IsEmpty), NotFound);
        builder.AddComponentParameter(5, nameof(RequestState.EmptyTitle), "No such probe");
        builder.AddComponentParameter(6, nameof(RequestState.ChildContent), (RenderFragment)(content =>
        {
            content.OpenElement(0, "h1");
            content.AddContent(1, Entity?.Name);
            content.CloseElement();
            content.OpenElement(2, "output");
            content.AddAttribute(3, "id", "tab");
            content.AddContent(4, TabIndex);
            content.CloseElement();

            if (WithTab)
            {
                content.OpenComponent<ProbeTab>(5);
                content.AddComponentParameter(6, nameof(ProbeTab.Probe), Probe);
                content.CloseComponent();
            }
        }));
        builder.CloseComponent();
    }
}

public sealed record ProbeVersion(string Tag, string Status, bool InForce);

/// <summary>A versioned detail page with nothing of its own: the versions it is given, newest first.</summary>
public sealed class ProbeVersionedPage : VersionedEntityDetailPageBase<ProbeEntity, ProbeVersion>
{
    [Parameter, EditorRequired] public IReadOnlyList<ProbeVersion> Given { get; set; } = [];

    protected override EntityType Type => EntityTypes.Blueprints;

    protected override string? EntityName => Entity?.Name;

    protected override IReadOnlyList<string> Tabs => [TabKeys.Overview, TabKeys.Versions, TabKeys.Audit];

    protected override IReadOnlyList<ProbeVersion> Versions => Given;

    protected override string TagOf(ProbeVersion version) => version.Tag;

    protected override string? StatusOf(ProbeVersion version) => version.Status;

    protected override ProbeVersion? Current => Given.FirstOrDefault(version => version.InForce);

    protected override Task<(string? Error, ProbeEntity? Entity)> FetchAsync(CancellationToken cancellation) =>
        Task.FromResult<(string?, ProbeEntity?)>((null, new ProbeEntity("platform/helm-web-service")));

    public ProbeVersion? InView => Selected;

    public IReadOnlyList<SwitchOption<string>> Options => VersionOptions;

    public string Href(string tag) => VersionHref(tag);

    public void Choose(string? tag) => OnVersionChanged(tag);

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "output");
        builder.AddContent(1, Selected?.Tag);
        builder.CloseElement();
    }
}

/// <summary>A component inside a page that opens a dialog of its own, the way a tab's row does.</summary>
public sealed class ProbeTab : LembosComponentBase
{
    public const string TabDialog = "keep-placement";

    [Parameter, EditorRequired] public Probe<ProbeEntity> Probe { get; set; } = null!;

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>
        {
            [TabDialog] = new(PermissionNames.AutomationWorkflowsWrite, () =>
            {
                Probe.DialogsOpened.Add(TabDialog);
                return Task.CompletedTask;
            })
        };

    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, "tab");
}
