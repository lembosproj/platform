using Lembos.Components.Layout;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace Lembos.Portal.Components.Shared;

/// <summary>One page of results: what came back, how many there are in total, and the pages near it.</summary>
public sealed record PagedItems<T>(int TotalCount, IReadOnlyList<T> Items, PageLinks? Links = null)
{
    public static PagedItems<T> Empty { get; } = new(0, []);

    public PageLinks Pages => Links ?? PageLinks.None;
}

/// <summary>Builds a page from what a connection field returned.</summary>
public static class PagedItems
{
    /// <param name="pageInfo">The connection's <c>pageInfo { ...PageLinks }</c>.</param>
    public static PagedItems<T> From<T>(int totalCount, IReadOnlyList<T>? nodes, IPageLinks? pageInfo, int pageSize) =>
        new(totalCount, nodes ?? [], PageLinks.From(pageInfo, totalCount, pageSize));
}

/// <summary>
/// The list half of a slice: search, facets, paging, and the three states a request can be in.
/// </summary>
/// <remarks>
/// A base class, not five copies of the same eighty lines. Copies begin to differ. For example, one page returns
/// to page one when the search narrows and another does not. The second page then shows an empty page of results
/// that do exist, and the catalogue looks as if it lost them.
/// <para>
/// Each page keeps only what is its own: the operation it sends, the columns it renders and the facets its query
/// accepts. Everything in this class is the part that must be the same on every list page.
/// </para>
/// <para>
/// Every list is drawn in <see cref="ModuleLayout"/>, so the module's frame stays on screen from one list to the next.
/// </para>
/// </remarks>
[Layout(typeof(ModuleLayout))]
public abstract class EntityListPageBase<TItem> : LembosPageBase
{
    protected const int PageSize = 25;

    private const string SearchParam = "q";

    /// <summary>Which aggregate this lists. Supplies the title, the rail's selection and the trail.</summary>
    protected abstract EntityType Type { get; }

    protected override PageDescriptor? Descriptor => Type.Descriptor();

    /// <summary>
    /// Query-string keys this page's operation accepts as filters, beyond search and page.
    /// </summary>
    /// <remarks>
    /// The page declares them, and the base does not infer them, so that the base knows which changes must fetch
    /// again. A facet that the page reads but does not list here is applied to the first request, but not again
    /// when the reader changes it. The control would change and the results would not.
    /// </remarks>
    protected virtual IReadOnlyList<string> Facets => [];

    protected PagedItems<TItem> Page { get; private set; } = PagedItems<TItem>.Empty;

    /// <summary>The first read is in flight, or the read after a failure. Nothing is on screen to keep.</summary>
    protected bool Busy { get; private set; } = true;

    /// <summary>
    /// A read is in flight over rows that are on screen, after the reader changed the search, a filter or the page.
    /// </summary>
    /// <remarks>
    /// Not <see cref="Busy"/>, because a loading state takes the table away the moment the read starts. A read that
    /// comes back quickly then shows as a blank flash and a new table, as if the whole page had loaded again. The
    /// rows stay until the new ones replace them, and the bar under the app bar marks the wait (<c>PageProgress</c>).
    /// </remarks>
    protected bool Refreshing { get; private set; }

    /// <summary>
    /// What the list shows during its first read: the Lembos mark filling with its colour, until the rows replace it.
    /// Passed to <c>RequestState</c> as its <c>BusyContent</c>.
    /// </summary>
    /// <remarks>
    /// Not a spinner, and not an outline of the rows. The frame around it stays on screen (<see cref="ModuleLayout"/>),
    /// and an outline whose rows differed from the real ones in height and columns made the swap a jump.
    /// </remarks>
    protected static RenderFragment LoadingMark { get; } = builder =>
    {
        builder.OpenComponent<LogoLoading>(0);
        builder.CloseComponent();
    };

    /// <summary>Whether the last read succeeded, so its rows are on screen to keep while the next read runs.</summary>
    private bool _shown;

    /// <summary>Counts reads, so that only the newest one's answer is shown.</summary>
    private int _reads;

    protected string? Error { get; private set; }

    protected string? Search { get; private set; }

    /// <summary>The page the address names. Its cursor is what <see cref="FetchAsync"/> reads.</summary>
    protected PageInView PageInView { get; private set; } = PageInView.First;

    /// <summary><c>first</c> for this page's connection field.</summary>
    protected int? First => PageInView.FirstOf(PageSize);

    /// <summary><c>after</c> for this page's connection field.</summary>
    protected string? After => PageInView.After;

    /// <summary><c>last</c> for this page's connection field.</summary>
    protected int? Last => PageInView.LastOf(PageSize);

    /// <summary><c>before</c> for this page's connection field.</summary>
    protected string? Before => PageInView.Before;

    /// <summary>
    /// The page number the address names, for a list that a page reads whole and pages in memory
    /// (<see cref="InMemoryPage"/>).
    /// </summary>
    /// <remarks>
    /// Such a list has no cursors, so <see cref="PageInView"/> reads its address as page one. Its pages are numbers,
    /// and <see cref="Pager"/> shows them, with <see cref="OnInMemoryPageChanged"/>.
    /// </remarks>
    protected int InMemoryPageNumber { get; private set; } = 1;

    /// <summary>The number of pages <see cref="InMemoryPageNumber"/> counts in.</summary>
    protected int InMemoryPageCount => InMemoryPage.CountFor(Page.TotalCount, PageSize);

    /// <summary>True when a request has succeeded and returned nothing. Never true while busy or failed.</summary>
    protected bool IsEmpty => !Busy && Error is null && Page.TotalCount == 0;

    /// <summary>
    /// "Nothing here" and "nothing matches" are different facts and must not share a message.
    /// </summary>
    /// <remarks>
    /// An empty search result shown as "none yet" tells the reader that the catalogue is empty when it is only
    /// filtered. The next thing they do is create a duplicate of something that already exists.
    /// </remarks>
    protected bool IsFiltered => Search is { Length: > 0 } || ActiveFilterCount > 0;

    /// <summary>
    /// How many facets are set. Search is excluded: it has its own always-visible box, so counting it would
    /// report a filter the reader can already see.
    /// </summary>
    protected int ActiveFilterCount => Facets.Count(facet => Facet(facet) is not null);

    protected string EmptyTitle =>
        IsFiltered ? $"No {Type.Label.ToLowerInvariant()} match" : $"No {Type.Label.ToLowerInvariant()} yet";

    protected virtual string EmptyDescription =>
        IsFiltered
            ? "Nothing matches the current filters. Clear them to see everything."
            : "Nothing has been declared here yet.";

    /// <summary>Sends this page's operation. The only part a slice has to write.</summary>
    /// <returns>
    /// The server's message on failure, or the page of results. It is a tuple, not an exception, because a refused
    /// request is an ordinary outcome here. The message is written for a caller, and it is what the page shows.
    /// </returns>
    protected abstract Task<(string? Error, PagedItems<TItem>? Results)> FetchAsync(CancellationToken cancellation);

    /// <summary>The current value of a facet, straight from the URL.</summary>
    protected string? Facet(string key) => _facetValues.GetValueOrDefault(key);

    /// <summary>
    /// The entity id that a facet holds, parsed.
    /// </summary>
    /// <remarks>
    /// Null for a value that does not parse, not an exception. Facets come from the address bar, and a hand-edited
    /// or cut-off id should show the unfiltered list, not an error. It is here so that each list page that filters
    /// by a related entity does not write this line for itself.
    /// </remarks>
    protected Guid? FacetId(string key) => Guid.TryParse(Facet(key), out var id) ? id : null;

    /// <summary>
    /// The facet that narrows a list to what the reader's groups own. A page offering it lists it in
    /// <see cref="Facets"/>, shows a switch bound to <see cref="IsMine"/>, and passes
    /// <see cref="OwnerFilterAsync"/> to its query.
    /// </summary>
    protected const string MineFacet = "mine";

    [Inject] private AuthenticationStateProvider AuthState { get; set; } = null!;

    protected bool IsMine => string.Equals(Facet(MineFacet), "true", StringComparison.OrdinalIgnoreCase);

    protected void SetMine(bool mine) => SetFacet(MineFacet, mine ? "true" : null);

    /// <summary>
    /// The owners to filter by: the reader's groups when "mine" is on, otherwise null for no filter. Empty when
    /// the reader belongs to no group. An empty list matches nothing, which is the right result of "mine" for them.
    /// </summary>
    protected async Task<IReadOnlyList<Guid>?> OwnerFilterAsync(
        IOrchestratorClient orchestrator,
        CancellationToken cancellation) =>
        IsMine ? await MyGroups.IdsAsync(AuthState, orchestrator, cancellation) : null;

    private Dictionary<string, string?> _facetValues = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sets a facet and returns to the first page.
    /// </summary>
    /// <remarks>
    /// Writes the URL and lets the navigation that follows start the fetch. It does not also fetch here, because
    /// doing both sends the request twice for every change.
    /// </remarks>
    protected void SetFacet(string key, string? value)
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[key] = string.IsNullOrWhiteSpace(value) ? null : value;
        SetQueryParams(parameters);
    }

    protected void OnSearchChanged(string? value)
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[SearchParam] = string.IsNullOrWhiteSpace(value) ? null : value;
        SetQueryParams(parameters);
    }

    /// <summary>Opens a page from the pager: its number and its cursor go into the address.</summary>
    protected void OnPageChanged(PageLink link) => SetQueryParams(PageInView.ParamsOf(link));

    /// <summary>Opens a page of a list paged in memory: only its number goes into the address.</summary>
    protected void OnInMemoryPageChanged(int number) => OnPageChanged(new PageLink(number));

    /// <summary>Clears search and every facet in one navigation, so that the empty state can offer a way out.</summary>
    protected void ClearFilters()
    {
        var cleared = PageInView.ParamsOf(null);
        cleared[SearchParam] = null;

        foreach (var facet in Facets)
            cleared[facet] = null;

        SetQueryParams(cleared);
    }

    /// <summary>Reads the URL into state. Synchronous, so the controls are correct on the first render.</summary>
    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        Search = query.Get(SearchParam) is { Length: > 0 } value ? value : null;

        PageInView = PageInView.From(query);

        // Clamped: the number arrives from the address bar, and a hand-edited ?page=0 should land on page one.
        InMemoryPageNumber = Math.Max(1, query.Get<int>(PageInView.NumberParam) ?? 1);

        _facetValues = Facets.ToDictionary(
            facet => facet,
            facet => query.Get(facet) is { Length: > 0 } facetValue ? facetValue : null,
            StringComparer.OrdinalIgnoreCase);
    }

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query)
    {
        var changed = query.WasChanged(SearchParam)
                      || PageInView.WasChanged(query)
                      || Facets.Any(query.WasChanged);

        if (changed || Busy)
            await Load();
    }

    protected async Task Load()
    {
        var read = ++_reads;

        if (_shown)
            Refreshing = true;
        else
            Busy = true;

        Error = null;
        ReadingStarted();
        StateHasChanged();

        string? error;
        PagedItems<TItem>? results;

        try
        {
            (error, results) = await FetchAsync(ComponentCancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The reader navigated away mid-request. Leaving Busy set is deliberate: this component is being
            // disposed, and flipping it to a failed state would render an error into a page nobody is on.
            return;
        }

        // A reader who types a search or clicks through filters starts a read before the last one answers. The
        // answers can arrive in either order, and the older one would put rows for an earlier filter under the new one.
        if (read != _reads)
            return;

        Error = error;
        Page = results ?? PagedItems<TItem>.Empty;
        _shown = error is null;
        Busy = false;
        Refreshing = false;
        ReadingEnded();
        StateHasChanged();

        await FollowShownAsync();
    }

    // ── Keeping up ──

    /// <summary>
    /// Re-reads the page of results without the page showing that it is doing so.
    /// </summary>
    /// <remarks>
    /// <see cref="Load"/> marks the list as updating. That is right when the reader changed a filter. It is wrong when
    /// a row changed, because nobody asked: a status chip would bring a progress bar with it.
    /// Errors are ignored for the same reason as in the detail page's quiet refresh. A list that is out of date for
    /// a moment is better than an error page for a request that nobody made.
    /// </remarks>
    protected async Task RefreshQuietlyAsync()
    {
        var read = _reads;

        try
        {
            var (error, results) = await FetchAsync(ComponentCancellationToken);

            // A read the reader started meanwhile has the newer filter, so its answer wins.
            if (error is null && results is not null && read == _reads)
            {
                Page = results;
                await FollowShownAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // The page went away.
        }
    }

    /// <summary>A list refreshes when a row it shows changes, or when a row of its type is added or removed.</summary>
    protected override Task OnActivitySettledAsync() => RefreshQuietlyAsync();

    /// <summary>
    /// Tells the watcher what is on screen: this page's rows by id, and the population by type.
    /// </summary>
    /// <remarks>
    /// It follows the rows after every read, because paging and filtering change them. It follows the type every
    /// time too. That costs nothing when the type is already followed, and a list then never depends on which load
    /// came first.
    /// </remarks>
    private async Task FollowShownAsync()
    {
        FollowRows(Page.Items.Select(item => EntityShape.IdOf(item)).OfType<Guid>());
        await FollowTypeAsync(Type.TypeName);
    }
}
