using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>A page a pager can open: its number, and the cursor that reads it. Page one needs no cursor.</summary>
/// <param name="After">Read the page after this cursor, with <c>first</c>.</param>
/// <param name="Before">Read the page before this cursor, with <c>last</c>.</param>
public sealed record PageLink(int Number, string? After = null, string? Before = null);

/// <summary>
/// Where a cursor-paged list stands: the page in view, how many pages there are, and the pages near it that a pager can
/// open (ADR017).
/// </summary>
/// <remarks>
/// A cursor cannot open page 9 from page 2 the way <c>skip</c> could. The server gives the cursors of the pages near
/// the one in view, with their numbers, and page one is always one step away. A far page is reached through the pages
/// on the way to it.
/// </remarks>
public sealed record PageLinks(int Current, int Count, IReadOnlyList<PageLink> Nearby)
{
    public static PageLinks None { get; } = new(1, 1, []);

    /// <summary>The link to page <paramref name="number"/>, if the pager can open it from here.</summary>
    public PageLink? To(int number) =>
        number == 1 ? new PageLink(1) : Nearby.FirstOrDefault(link => link.Number == number);

    /// <summary>The pages a connection's <c>pageInfo</c> says are near the one it read.</summary>
    /// <param name="info">Null when the read failed or the list is empty.</param>
    /// <param name="totalCount">Every row the filters match, to count the pages by.</param>
    /// <param name="pageSize">How many rows a page holds.</param>
    public static PageLinks From(IPageLinks? info, int totalCount, int pageSize)
    {
        if (info is null)
            return None;

        var count = Math.Max(1, (totalCount + pageSize - 1) / pageSize);

        // The page in view is not in pageInfo, but its neighbours are numbered: the next page holds the number after it
        // and the previous page the number before it.
        var current = info.ForwardCursors.Count > 0 ? info.ForwardCursors[0].Page - 1
            : info.BackwardCursors.Count > 0 ? info.BackwardCursors[^1].Page + 1
            : info.HasPreviousPage ? count
            : 1;

        // Page one is opened without a cursor, so its address is the list's own and it reads the newest rows.
        IReadOnlyList<PageLink> nearby =
        [
            .. info.BackwardCursors
                .Where(cursor => cursor.Page > 1)
                .Select(cursor => new PageLink(cursor.Page, Before: cursor.Cursor)),
            .. info.ForwardCursors.Select(cursor => new PageLink(cursor.Page, After: cursor.Cursor))
        ];

        return new PageLinks(Math.Clamp(current, 1, count), count, nearby);
    }
}

/// <summary>The page a list's address names: its number, and the cursor that reads it.</summary>
/// <remarks>
/// The number is what the pager shows; the cursor is what the server reads. A cursor that the address does not carry
/// means page one, whatever number the address holds, because a number alone cannot say which rows it was.
/// </remarks>
public readonly record struct PageInView(int Number, string? After, string? Before)
{
    public const string NumberParam = "page";
    public const string AfterParam = "after";
    public const string BeforeParam = "before";

    public static PageInView First { get; } = new(1, null, null);

    /// <summary>The page a pager link opens, for a list that keeps its page in a field rather than the address.</summary>
    public static PageInView Of(PageLink link) => new(link.Number, link.After, link.Before);

    /// <summary><c>first</c> for the server: the page size, unless the page is read backwards.</summary>
    public int? FirstOf(int pageSize) => Before is null ? pageSize : null;

    /// <summary><c>last</c> for the server: the page size when the page is read backwards from a cursor.</summary>
    public int? LastOf(int pageSize) => Before is null ? null : pageSize;

    public static PageInView From(QueryParamState query)
    {
        var after = query.Get(AfterParam) is { Length: > 0 } afterCursor ? afterCursor : null;
        var before = after is null && query.Get(BeforeParam) is { Length: > 0 } beforeCursor ? beforeCursor : null;

        return after is null && before is null
            ? First
            : new PageInView(Math.Max(2, query.Get<int>(NumberParam) ?? 2), after, before);
    }

    /// <summary>Whether a change to the address changed the page.</summary>
    public static bool WasChanged(QueryParamState query) =>
        query.WasChanged(NumberParam) || query.WasChanged(AfterParam) || query.WasChanged(BeforeParam);

    /// <summary>The address of <paramref name="link"/>'s page, as query parameters to set.</summary>
    public static Dictionary<string, string?> ParamsOf(PageLink? link) =>
        new()
        {
            [NumberParam] = link is { Number: > 1 } ? link.Number.ToString() : null,
            [AfterParam] = link?.After,
            [BeforeParam] = link?.Before
        };
}
