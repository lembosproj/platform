using System.Collections.Immutable;
using System.Text.Json;
using GreenDonut.Data;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Application.Common;

/// <summary>
/// The keyset pages a list's connection field returns (ADR009): a page of rows read after a cursor, ordered by a key
/// that ends on something unique, so a cursor stays on its row when rows are added before it.
/// </summary>
/// <remarks>
/// A read store reads a page of entities and maps it to a page of models here. The models keep the cursors of the
/// entities they came from, including the cursors of nearby pages, which hold a page number.
/// </remarks>
public static class KeysetPages
{
    /// <summary>
    /// The most rows a page holds. The schema refuses a larger <c>first</c> or <c>last</c>; the stores read no more
    /// than this for any other caller.
    /// </summary>
    public const int MaxPageSize = 50;

    /// <summary>
    /// The paging a caller asked for, with a size of at most <see cref="MaxPageSize"/>, and with relative cursors.
    /// </summary>
    /// <remarks>
    /// Asking for no size reads <see cref="Paging.DefaultPageSize"/> rows, as the offset lists do. Relative cursors are
    /// turned on here as well as in the schema's paging options, so a page always has a number and a connection always
    /// fills <c>forwardCursors</c> and <c>backwardCursors</c>, whoever built the arguments.
    /// </remarks>
    public static PagingArguments Capped(this PagingArguments paging) =>
        paging with
        {
            EnableRelativeCursors = true,
            First = paging is { First: null, Last: null }
                ? Paging.DefaultPageSize
                : paging.First is { } first ? Math.Min(first, MaxPageSize) : null,
            Last = paging.Last is { } last ? Math.Min(last, MaxPageSize) : null
        };

    /// <summary>How many rows a page of <paramref name="paging"/> asks for.</summary>
    public static int SizeOf(PagingArguments paging) =>
        paging.First ?? paging.Last ?? Paging.DefaultPageSize;

    /// <summary>
    /// Maps a page of one type to a page of another. Each item keeps the cursor of the item it came from, and the page
    /// keeps its number, so the cursors of nearby pages still work.
    /// </summary>
    /// <param name="paging">The paging that read <paramref name="page"/>, for the size its numbers count in.</param>
    /// <param name="map">The item for one row, or null to leave the row out.</param>
    /// <remarks>
    /// A row left out still moves the cursors past it. A filter that only the aggregate can answer is applied to the
    /// page after it is read, so such a page can hold fewer rows than were asked for, as the offset lists do.
    /// </remarks>
    public static Page<TTarget> MapItems<TSource, TTarget>(
        this Page<TSource> page,
        PagingArguments paging,
        Func<TSource, TTarget?> map)
        where TTarget : class
    {
        var items = ImmutableArray.CreateBuilder<TTarget>(page.Count);
        var sources = ImmutableArray.CreateBuilder<int>(page.Count);

        foreach (var entry in page.Entries)
        {
            if (map(entry.Item) is not { } item)
                continue;

            items.Add(item);
            sources.Add(entry.Index);
        }

        if (page is { Index: { } index, TotalCount: { } total })
        {
            // A page with a number makes two kinds of cursor: one for a row (offset, page and total all zero) and one
            // for a nearby page. Each is asked of the source page in the same way, so both mean what they meant there.
            return Page<TTarget>.Create(
                items.ToImmutable(),
                sources.ToImmutable(),
                page.HasNextPage,
                page.HasPreviousPage,
                edge => edge is { Offset: 0, PageIndex: 0, TotalCount: 0 }
                    ? page.CreateCursor(page.Entries[edge.Node])
                    : page.CreateCursor(page.Entries[edge.Node], edge.Offset),
                index,
                SizeOf(paging),
                total);
        }

        return Page<TTarget>.Create(
            items.ToImmutable(),
            sources.ToImmutable(),
            page.HasNextPage,
            page.HasPreviousPage,
            source => page.CreateCursor(page.Entries[source]),
            page.TotalCount);
    }

    // ── Pages of rows already in memory ──

    /// <summary>
    /// A keyset page of rows that are filtered in memory, because the filter is a rule only the aggregate can answer.
    /// The cursor holds the key of its row, so it stays on that row when rows are added before it, as a database
    /// keyset does.
    /// </summary>
    /// <param name="rows">Every row the filter matched, in any order.</param>
    /// <param name="keyOf">The row's place in the order. It ends on something unique, so no two rows tie.</param>
    /// <param name="order">The order of the keys.</param>
    /// <param name="paging">The paging the caller asked for.</param>
    /// <typeparam name="TKey">A record of plain values, because the cursor holds it as JSON.</typeparam>
    /// <remarks>
    /// The page always has a number and a total, so a caller gets the cursors of nearby pages. A cursor for a nearby
    /// page holds the key of a row and how many pages past it to go, as Hot Chocolate's relative cursors do.
    /// </remarks>
    public static Page<T> ToKeysetPage<T, TKey>(
        this IEnumerable<T> rows,
        Func<T, TKey> keyOf,
        IComparer<TKey> order,
        PagingArguments paging)
    {
        paging = paging.Capped();

        var sorted = rows.OrderBy(keyOf, order).ToList();
        var total = sorted.Count;
        var size = SizeOf(paging);

        // The rows after `after` and before `before`, as [start, end). A cursor whose row is gone still has a place,
        // because its key does.
        var start = 0;
        var end = total;

        if (paging.After is { } after)
        {
            var cursor = Decode<TKey>(after, nameof(paging.After));
            start = FirstIndex(sorted, row => order.Compare(keyOf(row), cursor.Key) > 0) + cursor.Offset * size;
        }

        if (paging.Before is { } before)
        {
            var cursor = Decode<TKey>(before, nameof(paging.Before));
            end = FirstIndex(sorted, row => order.Compare(keyOf(row), cursor.Key) >= 0) + cursor.Offset * size;
        }

        start = Math.Clamp(start, 0, total);
        end = Math.Clamp(end, start, total);

        int first;
        int last;

        if (paging.Last is not null)
        {
            last = end;
            first = Math.Max(start, end - size);
        }
        else
        {
            first = start;
            last = Math.Min(end, start + size);
        }

        return Page<T>.Create(
            [.. sorted.Skip(first).Take(last - first)],
            hasNextPage: last < total,
            hasPreviousPage: first > 0,
            edge => Encode(keyOf(edge.Node), edge.Offset),
            index: (first + size - 1) / size + 1,
            requestedPageSize: size,
            totalCount: total);
    }

    private static int FirstIndex<T>(List<T> sorted, Predicate<T> match) =>
        sorted.FindIndex(match) is var index and >= 0 ? index : sorted.Count;

    private sealed record MemoryCursor<TKey>(TKey Key, int Offset);

    private static string Encode<TKey>(TKey key, int offset) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new MemoryCursor<TKey>(key, offset)));

    private static MemoryCursor<TKey> Decode<TKey>(string cursor, string argument)
    {
        try
        {
            return JsonSerializer.Deserialize<MemoryCursor<TKey>>(Convert.FromBase64String(cursor))
                   ?? throw new JsonException();
        }
        catch (Exception exception) when (exception is FormatException or JsonException or NotSupportedException)
        {
            throw NotACursor(argument);
        }
    }

    /// <summary>
    /// The answer to a cursor this list did not give, such as one cut short in a link or taken from another list.
    /// </summary>
    public static ValidationException NotACursor(string argument) =>
        new(new Dictionary<string, string[]>
        {
            [argument.ToLowerInvariant()] =
                ["This is not a cursor this list gave. Read the list again from its first page."]
        });
}
