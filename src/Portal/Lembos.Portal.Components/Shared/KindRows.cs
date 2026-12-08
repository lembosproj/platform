using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The rows of one kind in a list of several kinds (<see cref="MultiTypePage"/>), read from the start, a block at a
/// time, as far as a page needs them.
/// </summary>
/// <remarks>
/// <see cref="MultiTypePage"/> asks for rows by their place in the kind, such as rows 40 to 55. A connection reads by
/// cursor, and a cursor names a row, not a place. So the rows are read in order: each block's <c>pageInfo</c> names the
/// cursor of the next block, and the rows already read serve a page that goes back.
/// </remarks>
public sealed class KindRows<T>
{
    private readonly List<T> _rows = [];

    /// <summary>The cursor of the next block, or null when the kind has no more rows.</summary>
    private string? _next;

    /// <param name="firstBlock">The first block, read with <c>first</c> set to the block size.</param>
    /// <param name="pageInfo">The first block's <c>pageInfo { ...PageLinks }</c>.</param>
    public KindRows(IReadOnlyList<T>? firstBlock, IPageLinks? pageInfo) => Add(firstBlock, pageInfo);

    /// <summary>The rows read so far, in the order the server lists them.</summary>
    public IReadOnlyList<T> Rows => _rows;

    /// <summary>
    /// The rows from <paramref name="skip"/>, as many as <paramref name="take"/>, reading the blocks before them that
    /// have not been read yet.
    /// </summary>
    /// <param name="readAfter">
    /// Reads the block after a cursor, with <c>first</c> set to the size of the first block, so that the next cursor
    /// in its <c>pageInfo</c> is the next block's.
    /// </param>
    public async Task<(string? Error, IReadOnlyList<T> Rows)> SliceAsync(
        int skip,
        int take,
        Func<string, Task<(string? Error, IReadOnlyList<T>? Nodes, IPageLinks? PageInfo)>> readAfter)
    {
        while (_rows.Count < skip + take && _next is { } cursor)
        {
            var (error, nodes, pageInfo) = await readAfter(cursor);

            if (error is not null)
                return (error, []);

            // A reader who pages quickly starts a second read of the same block before the first answers. Only the
            // first answer is added, or the block's rows would be held twice.
            if (_next == cursor)
                Add(nodes, pageInfo);
        }

        return (null, [.. _rows.Skip(skip).Take(take)]);
    }

    private void Add(IReadOnlyList<T>? nodes, IPageLinks? pageInfo)
    {
        _rows.AddRange(nodes ?? []);
        _next = pageInfo?.ForwardCursors.OrderBy(next => next.Page).FirstOrDefault()?.Cursor;
    }
}
