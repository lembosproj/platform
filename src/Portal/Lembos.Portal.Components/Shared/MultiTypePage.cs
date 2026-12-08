namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One page of a list made of several kinds, one after another: a system's components, then its APIs, then its
/// resources. Each kind is its own paged query.
/// </summary>
/// <remarks>
/// So a page of the whole list is a series of slices, such as the end of one kind and the start of the next. The total
/// of every kind is enough to say which rows of which kind a page holds. So a page far down the list reads nothing of
/// the kinds that come before it. Within a kind, <see cref="KindRows{T}"/> reads up to the slice.
/// </remarks>
public static class MultiTypePage
{
    /// <summary>The rows of one kind that a page holds, in the form that the kind's query takes them.</summary>
    public readonly record struct Slice(EntityType Type, int Skip, int Take);

    /// <param name="totals">Every kind, in the order the list shows them, with its whole count.</param>
    /// <param name="selected">
    /// The slug of a kind, to show that kind alone, or <see cref="CatalogEntryTable.AllTypes"/>.
    /// </param>
    /// <param name="page">The page number, from one.</param>
    /// <param name="size">Rows per page.</param>
    public static IReadOnlyList<Slice> Of(
        IReadOnlyList<(EntityType Type, int Total)> totals,
        string selected,
        int page,
        int size)
    {
        var skip = (Math.Max(1, page) - 1) * size;
        var wanted = size;
        var slices = new List<Slice>();

        foreach (var (kind, total) in totals)
        {
            if (wanted == 0)
                break;

            if (selected != CatalogEntryTable.AllTypes && kind.Slug != selected)
                continue;

            if (skip >= total)
            {
                skip -= total;
                continue;
            }

            var take = Math.Min(wanted, total - skip);
            slices.Add(new Slice(kind, skip, take));
            wanted -= take;
            skip = 0;
        }

        return slices;
    }
}
