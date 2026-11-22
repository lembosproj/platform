namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One page of a list that is already in hand.
/// </summary>
/// <remarks>
/// Paging in the browser. The list pages must never do this, but here it is right.
/// <para>
/// The difference is where the data comes from. A catalogue listing is a query with its own <c>skip</c> and
/// <c>take</c>. Paging it in the browser would mean fetching every row to show twenty-five, which a list page must
/// never do. These lists are part of an aggregate that has <em>already</em> arrived. An Api's spec versions come back
/// inside the Api, because a contract's history is part of what a contract is. The rows are in memory whatever this
/// does, and the only question left is how many to show on screen.
/// </para>
/// <para>
/// That question still matters. An Api versioned weekly for two years has a hundred rows. A card that rendered all of
/// them would be a page of history under a heading that promised a summary.
/// </para>
/// </remarks>
public static class InMemoryPage
{
    /// <summary>The rows to show for a page number, clamped so that a stale number cannot show an empty page.</summary>
    public static IReadOnlyList<T> Of<T>(IReadOnlyList<T> all, int page, int size)
    {
        if (all.Count == 0)
            return all;

        var lastPage = CountFor(all.Count, size);
        var current = Math.Clamp(page, 1, lastPage);

        return [.. all.Skip((current - 1) * size).Take(size)];
    }

    /// <summary>How many pages the list has. One when it is empty, so that a pager never renders for nothing.</summary>
    public static int CountFor(int total, int size) => Math.Max(1, (total + size - 1) / size);
}
