using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

/// <remarks>
/// In code-behind, not in the component's <c>@code</c>, because plain C# reads these members (the pages that fetch a
/// page of contents), and the formatter compiles without the Razor generator.
/// </remarks>
public partial class CatalogEntryTable
{
    /// <summary>The chip value for no type filter. It is not a type slug, so it cannot collide with one.</summary>
    public const string AllTypes = "*";

    public const int PerPage = 15;

    /// <summary>The permission the page reads the set with, which its filter sheet opens under.</summary>
    [Parameter, EditorRequired] public string ReadPermission { get; set; } = string.Empty;

    /// <summary>The sheet's key in the address, one per table: a Dependencies tab has two.</summary>
    private string FilterKey => $"filters-{Title.ToLowerInvariant().Replace(' ', '-')}";

    /// <summary>
    /// Every kind the grouping can hold, with what it holds of each, including none: a kind that vanished when its
    /// count was zero made "no APIs" read the same as "APIs are not a thing here".
    /// </summary>
    private RenderFragment KindFilter => builder =>
    {
        builder.OpenComponent<FilterMenu>(0);
        builder.AddComponentParameter(1, nameof(FilterMenu.Label), "Type");
        builder.AddComponentParameter(2, nameof(FilterMenu.Value), Selected == AllTypes ? null : Selected);
        builder.AddComponentParameter(3, nameof(FilterMenu.ValueChanged),
            EventCallback.Factory.Create<string?>(this, value => SelectedChanged.InvokeAsync(value ?? AllTypes)));
        builder.AddComponentParameter(4, nameof(FilterMenu.Options),
            (IReadOnlyList<(string, string)>)[.. Types.Select(kind => (kind.Slug, $"{kind.Label} ({CountOf(kind)})"))]);
        builder.AddComponentParameter(5, nameof(FilterMenu.AnyText), $"All ({AllCount})");
        builder.CloseComponent();
    };

    /// <summary>What the list is, such as "Depends on" or "Contents", shown in the panel's head.</summary>
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>The actions on the set, at the end of the head.</summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>What a row offers at its end, such as removing it. Nothing is drawn for a row it renders nothing for.</summary>
    [Parameter] public RenderFragment<CatalogEntry>? RowActions { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<CatalogEntry> Entries { get; set; } = [];

    /// <summary>Every entity type this grouping can hold, whether or not it holds any.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<EntityType> Types { get; set; } = [];

    [Parameter] public string Selected { get; set; } = AllTypes;

    [Parameter] public EventCallback<string> SelectedChanged { get; set; }

    /// <summary>
    /// The whole count of each entity type, by slug, when <see cref="Entries"/> is the page that the caller fetched and
    /// not the whole set.
    /// </summary>
    /// <remarks>
    /// Null for a set that arrives whole, which this table pages itself. For example, a component's dependencies come
    /// back inside the component. A grouping's contents grow without limit, so the caller pages those on the server.
    /// </remarks>
    [Parameter] public IReadOnlyDictionary<string, int>? Totals { get; set; }

    [Parameter] public int Page { get; set; } = 1;

    [Parameter] public EventCallback<int> PageChanged { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public string? Error { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    [Parameter] public string EmptyTitle { get; set; } = "Nothing here yet";

    [Parameter] public string? EmptyDescription { get; set; }

    /// <summary>How it shares the tab's height with another list in the same tab.</summary>
    [Parameter] public ListSizing Sizing { get; set; } = ListSizing.Fill;

    private string? _search;

    /// <summary>
    /// Searched here only where this table holds every row. Where the caller pages on the server (<see cref="Totals"/>),
    /// the rows on screen are a page, and a search of them would say "nothing matches" of a name on the next one.
    /// </summary>
    private EventCallback<string?> SearchChanged =>
        Totals is null ? EventCallback.Factory.Create<string?>(this, SearchFor) : default;

    private async Task SearchFor(string? text)
    {
        _search = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        await PageChanged.InvokeAsync(1);
    }

    private bool Narrowed => Selected != AllTypes || _search is not null;

    private IReadOnlyList<CatalogEntry> Visible =>
    [
        .. Entries.Where(entry =>
            (Selected == AllTypes || entry.Type.Slug == Selected)
            && (_search is not { } text
                || entry.QualifiedName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || entry.Description?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))
    ];

    private int AllCount => Totals?.Values.Sum() ?? Entries.Count;

    private int CountOf(EntityType kind) =>
        Totals is null ? Entries.Count(entry => entry.Type == kind) : Totals.GetValueOrDefault(kind.Slug);

    private int VisibleCount =>
        Totals is null ? Visible.Count
        : Selected == AllTypes ? AllCount
        : Totals.GetValueOrDefault(Selected);

    /// <summary>
    /// The page on screen. It is the caller's page when the caller paged on the server. Otherwise this table cuts it
    /// from the whole set.
    /// </summary>
    private IReadOnlyList<CatalogEntry> Paged => Totals is null ? InMemoryPage.Of(Visible, Page, PerPage) : Visible;

    private int PageCount => InMemoryPage.CountFor(VisibleCount, PerPage);
}
