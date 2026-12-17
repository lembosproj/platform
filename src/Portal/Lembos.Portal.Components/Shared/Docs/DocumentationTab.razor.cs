using Lembos.Components.Services;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Docs.Dialogs;
using Lembos.Portal.Components.Shared.Search;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Docs;

/// <summary>
/// An entity's Docs tab: the documentation its team keeps in a repository, read at a commit, with its pages beside the
/// one open.
/// </summary>
/// <remarks>
/// <para>
/// <b>The page is HTML Lembos made safe</b>, rendered by the Orchestrator before any browser sees it: no HTML the page
/// wrote, links only to <c>https:</c>, <c>mailto:</c> or another page, images only from the snapshot. So it is drawn as
/// it comes, and the tab adds nothing to it but styles.
/// </para>
/// <para>
/// <b>The page open is in the URL</b> (<see cref="PageParam"/>), so a link names a page, and a link between pages is an
/// address on this page the router follows.
/// </para>
/// <para>
/// <b>It follows its entity</b>, under which the documentation announces a read starting and ending. A read asked for
/// is shown as one, and the documentation read before stays until a read succeeds.
/// </para>
/// </remarks>
public partial class DocumentationTab : LembosComponentBase
{
    /// <summary>The URL parameter that names the page open, as in <c>?tab=docs&amp;doc=guides%2Frun.md</c>.</summary>
    /// <remarks>Not <c>page</c>, which a list tab's paging already uses.</remarks>
    public const string PageParam = "doc";

    /// <summary>What a search looked for, which the page opened from it marks until another page is opened.</summary>
    public const string MarkParam = "mark";

    // Distinct from the detail page's own keys, which this tab sits beside.
    private const string SourceDialog = "documentation-source";

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private LayoutService Layout { get; set; } = null!;

    [Parameter, EditorRequired] public DocumentedEntity Of { get; set; } = null!;

    [Parameter, EditorRequired] public Guid SubjectId { get; set; }

    private IDocumentationFields? Documentation { get; set; }
    private IDocumentationPageFields? Page { get; set; }
    private bool Busy { get; set; } = true;
    private string? Error { get; set; }

    /// <summary>The page the URL names; null for the folder's first.</summary>
    private string? _path;

    private ElementReference _article;
    private ElementReference _body;
    private ElementReference _reading;

    /// <summary>The page last drawn, so only another page is scrolled to its top or to its heading.</summary>
    private string? _shownPath;
    private ElementReference _splitter;
    private ElementReference _outlineSplitter;

    /// <summary>The page and theme whose diagrams were last drawn, so a render that changed neither draws nothing.</summary>
    private string? _drawn;

    /// <summary>What the tab on screen was read for, so a navigation that changed none of it reads nothing.</summary>
    private string? _loaded;

    private string Query => $"{SubjectId}|{_path}";

    protected override bool DialogsReady => !Busy && Error is null;

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            [SourceDialog] = new(Of.WritePermission, SetSourceAsync)
        };

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        _path = query.Get(PageParam) is { Length: > 0 } path ? path : null;
        _mark = query.Get(MarkParam) is { Length: > 0 } mark ? mark : null;
    }

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query)
    {
        if (_loaded is not null && _loaded != Query)
        {
            await LoadAsync();
            StateHasChanged();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loaded == Query)
            return;

        Follow(SubjectId);
        await LoadAsync();
        await OpenDialogFromUrlAsync();
    }

    protected override Task OnActivitySettledAsync() => LoadAsync();

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Layout.MajorUpdateOccurred += OnThemeChanged;
    }

    protected override void OnDisposing() => Layout.MajorUpdateOccurred -= OnThemeChanged;

    /// <summary>
    /// Draws the page's Mermaid blocks and shows its code in the read-only editor once the page is in the DOM (ADR021).
    /// The Orchestrator sends both as plain code, so a reader whose browser cannot do either still reads them.
    /// </summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (!RendererInfo.IsInteractive || Page is not { } page)
            return;

        var drawing = $"{Documentation?.Snapshot?.Commit}|{page.Path}|{page.Html.Length}|{Layout.IsDarkMode}|{_mark}";

        if (_drawn == drawing)
            return;

        _drawn = drawing;
        PortalInterop.FoundWords found;

        // What is drawn in the browser is extra: a page whose diagrams, code or handles fail there is still read as it
        // came, rather than ending the reader's session.
        try
        {
            await Interop.WatchSplitterAsync(_splitter, _body, "pages");

            if (Outline(page).Any())
                await Interop.WatchSplitterAsync(_outlineSplitter, _body, "outline");

            // Placed afresh only when another page opened: the marks cleared or the theme changed keep the reader's place.
            var opened = _shownPath != page.Path;
            _shownPath = page.Path;

            await Interop.ShowDocumentationPageAsync(
                _article, Layout.IsDarkMode, DocumentationMatches.TermsOf(_mark), toHeading: opened);
            await Interop.WatchOutlineAsync(_reading);

            found = _mark is null ? new PortalInterop.FoundWords(0, 0) : await Interop.FoundOnAsync(_article);
        }
        catch (JSException)
        {
            return;
        }

        if (found != _found)
        {
            _found = found;
            StateHasChanged();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) =>
        // Marshalled onto the renderer: the event is raised from wherever the preference changed.
        _ = InvokeAsync(async () =>
        {
            if (Page is not null && RendererInfo.IsInteractive)
            {
                _drawn = null;

                try
                {
                    await Interop.ShowDocumentationPageAsync(
                        _article, Layout.IsDarkMode, DocumentationMatches.TermsOf(_mark), toHeading: false);
                }
                catch (JSException) { }
            }
        });

    /// <summary>
    /// A link to another page of the folder, as the Orchestrator writes it into the page: this page's own address with
    /// the Docs tab and the page open.
    /// </summary>
    private string PageHref => $"{new Uri(Navigation.Uri).AbsolutePath}?tab={TabKeys.Docs}&{PageParam}={{path}}";

    private async Task LoadAsync()
    {
        _loaded = Query;
        Error = null;

        DocumentationRead read;

        try
        {
            read = await Of.Read(Orchestrator, SubjectId, _path, PageHref, ComponentCancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (read.Error is { } error)
        {
            Error = error;
        }
        else
        {
            Documentation = read.Documentation;
            Page = read.Page;
        }

        Busy = false;
    }

    /// <summary>Another page: what a search marked was on the page it opened, so it is not carried on.</summary>
    private string HrefOf(string path) =>
        HrefWith(new Dictionary<string, string?> { [PageParam] = path, [MarkParam] = null });

    private string? _mark;

    /// <summary>Where the current word the search marked is on the page, and how many there are.</summary>
    private PortalInterop.FoundWords _found = new(0, 0);

    private async Task GoToFoundAsync(int step)
    {
        try
        {
            _found = await Interop.GoToFoundAsync(_article, _found.Index + step);
        }
        catch (JSException) { }
    }

    /// <summary>Takes the marks off, as the page is without a search.</summary>
    private void ClearFound() => RemoveQueryParam(MarkParam);

    /// <summary>The search, narrowed to this entity's documentation, which a person can widen to everything.</summary>
    private Task SearchAsync() => PortalSearchButton.OpenAsync(Dialogs, new SearchScope(SubjectId, Of.Noun));

    /// <summary>
    /// A heading of the page open, through this page's own address: a bare fragment resolves against the Portal's base
    /// address, which would leave the entity's page.
    /// </summary>
    private string AnchorHref(string anchor) => $"{HrefWith(PageParam, Page?.Path ?? string.Empty)}#{anchor}";

    /// <summary>The page open: the one read, or the URL's while it is read.</summary>
    private string? OpenPath => Page?.Path ?? _path;

    private Task SetSourceAsync() => ShowSheetAsync<SetDocumentationSource>(
        Documentation?.Source is null ? $"Add the {Of.Noun}'s documentation" : $"Change where the {Of.Noun}'s documentation is",
        new DialogParameters<SetDocumentationSource>
        {
            { form => form.Noun, Of.Noun },
            { form => form.Current, Documentation?.Source },
            { form => form.OnSave, draft => Of.SetSource(Orchestrator, SubjectId, draft) }
        });

    private async Task RefreshAsync()
    {
        var outcome = await Of.Refresh(Orchestrator, SubjectId, ComponentCancellationToken);

        if (!outcome.Succeeded)
        {
            Snackbar.Add(outcome.Message ?? "The read was refused.", Severity.Error);
            return;
        }

        await LoadAsync();
    }

    private async Task ShowSheetAsync<TDialog>(string title, DialogParameters parameters) where TDialog : IComponent
    {
        var dialog = await Dialogs.ShowAsync<TDialog>(title, parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await LoadAsync();
    }

    // ── Wording ──

    /// <summary>Git's own short form of a commit; the whole one is in the tooltip.</summary>
    internal static string ShortCommit(string commit) => commit.Length > 12 ? commit[..12] : commit;

    /// <summary>
    /// A repository by its owner and name, <c>lembosproj/platform</c>, as its host shows it; the whole address is in the
    /// tooltip.
    /// </summary>
    internal static string RepositoryName(string repository)
    {
        var path = repository.Contains("://", StringComparison.Ordinal)
            ? new Uri(repository).AbsolutePath
            : repository[(repository.IndexOf(':') + 1)..];

        path = path.Trim('/');

        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^2]}/{parts[^1]}" : repository;
    }

    /// <summary>A source as a reader recognises it: the repository, then where in it.</summary>
    internal static string Describe(IDocumentationSourceFields source) =>
        source.Folder.Length == 0
            ? $"{source.Repository} at {source.Ref}"
            : $"{source.Repository} at {source.Ref}, in {source.Folder}";

    /// <summary>Whether two sources name the same place, so a snapshot of another one is said to be.</summary>
    internal static bool Same(IDocumentationSourceFields? left, IDocumentationSourceFields? right) =>
        left is not null && right is not null
        && left.Repository == right.Repository && left.Ref == right.Ref && left.Folder == right.Folder;

    /// <summary>The source of what is shown: the snapshot's, or the source set where nothing is read yet.</summary>
    internal static IDocumentationSourceFields? ShownFrom(IDocumentationFields documentation) =>
        (IDocumentationSourceFields?)documentation.Snapshot?.Source ?? documentation.Source;

    /// <summary>The folder in its host's web pages: of what is shown, or else of the source set.</summary>
    internal static string? FolderUrlOf(IDocumentationFields documentation) =>
        documentation.Snapshot?.Source.FolderUrl ?? documentation.Source?.FolderUrl;

    /// <summary>The headings an outline lists: the page's sections, not its title.</summary>
    internal static IEnumerable<IDocumentationHeadingFields> Outline(IDocumentationPageFields page) =>
        page.Headings.Where(heading => heading.Level is 2 or 3);
}
