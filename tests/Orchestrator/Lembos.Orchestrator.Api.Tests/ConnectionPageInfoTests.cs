using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>A connection's <c>pageInfo</c> holds the pages near the one read, with their numbers (ADR009).</summary>
[TestClass]
public class ConnectionPageInfoTests
{
    private sealed record Key(int Value);

    private static readonly IComparer<Key> Ascending = Comparer<Key>.Create((left, right) => left.Value.CompareTo(right.Value));

    // Why: the Portal's numbered pager reads forwardCursors and backwardCursors. Hot Chocolate fills them only from a
    // page that has a number, and an empty list there would leave a pager with previous and next alone.
    [TestMethod]
    public void APageReadByAStore_FillsTheNearbyPages_WithTheirNumbers()
    {
        // Given: 10 rows, 2 a page, read on page 2 by arguments that do not ask for relative cursors
        var rows = Enumerable.Range(1, 10).ToList();
        var first = rows.ToKeysetPage(row => new Key(row), Ascending, new PagingArguments(2));
        var second = rows.ToKeysetPage(
            row => new Key(row), Ascending, new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])));

        // When
        var info = new PageConnection<int>(second).PageInfo;

        // Then
        Assert.AreSequenceEqual([3, 4, 5], [.. info.ForwardCursors.Select(cursor => cursor.Page)]);
        Assert.AreSequenceEqual([1], [.. info.BackwardCursors.Select(cursor => cursor.Page)]);

        var fourth = rows.ToKeysetPage(
            row => new Key(row), Ascending, new PagingArguments(2, after: info.ForwardCursors[1].Cursor));
        Assert.AreSequenceEqual([7, 8], [.. fourth]);
    }
}
