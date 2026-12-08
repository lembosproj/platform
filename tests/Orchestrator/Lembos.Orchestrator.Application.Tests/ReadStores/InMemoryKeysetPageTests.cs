using GreenDonut.Data;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

/// <summary>
/// The lists filtered in memory (credentials, a build's deploys, an Activity search) page by key as a database keyset
/// does, so their cursors hold in the same way (ADR009).
/// </summary>
[TestClass]
public class InMemoryKeysetPageTests
{
    private sealed record Key(int Value);

    private static readonly IComparer<Key> Ascending = Comparer<Key>.Create((left, right) => left.Value.CompareTo(right.Value));

    private static Page<int> Read(IEnumerable<int> rows, PagingArguments paging) =>
        rows.ToKeysetPage(row => new Key(row), Ascending, paging);

    private static readonly int[] Rows = [20, 40, 60, 80, 100];

    [TestMethod]
    public void AfterACursor_ARowAddedBeforeIt_SkipsNothingAndRepeatsNothing()
    {
        // Given
        var first = Read(Rows, new PagingArguments(2));

        // When
        var second = Read([10, .. Rows], new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])));

        // Then
        Assert.AreSequenceEqual([20, 40], [.. first]);
        Assert.AreSequenceEqual([60, 80], [.. second]);
        Assert.IsTrue(second.HasPreviousPage);
        Assert.IsTrue(second.HasNextPage);
    }

    // Why: a cursor names a row by its key. When that row is gone, the cursor must still find its place rather than
    // start the list again.
    [TestMethod]
    public void AfterACursor_WhoseRowIsGone_ReadsFromWhereItWas()
    {
        var first = Read(Rows, new PagingArguments(2));

        var second = Read([20, 60, 80, 100], new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])));

        Assert.AreSequenceEqual([60, 80], [.. second]);
    }

    [TestMethod]
    public void BeforeACursor_WithLast_ReadsThePageBeforeIt()
    {
        var first = Read(Rows, new PagingArguments(2));
        var second = Read(Rows, new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])));

        var back = Read(Rows, new PagingArguments(last: 2, before: second.CreateCursor(second.Entries[0])));

        Assert.AreSequenceEqual([20, 40], [.. back]);
        Assert.IsFalse(back.HasPreviousPage);
        Assert.IsTrue(back.HasNextPage);
    }

    // Why: a pager offers the pages near the one in view by number. The cursor of page 3, made on page 1, must read
    // page 3's rows.
    [TestMethod]
    public void ARelativeCursor_ReadsThePageItNumbers()
    {
        var first = Read(Rows, new PagingArguments(2) { EnableRelativeCursors = true });

        var third = Read(Rows, new PagingArguments(2, after: first.CreateCursor(first.Entries[^1], 1)));

        Assert.AreEqual(1, first.Index);
        Assert.AreEqual(5, first.TotalCount);
        Assert.AreEqual(3, third.Index);
        Assert.AreSequenceEqual([100], [.. third]);
    }

    [TestMethod]
    public void ACursorThatDoesNotParse_IsRefusedAsTheCallers() =>
        Assert.ThrowsExactly<ValidationException>(() => Read(Rows, new PagingArguments(2, after: "not-a-cursor")));

    [TestMethod]
    public void ASizeOverTheCap_ReadsTheCap()
    {
        var page = Read(Enumerable.Range(1, 80), new PagingArguments(500));

        Assert.AreEqual(KeysetPages.MaxPageSize, page.Count);
    }

    // Why: a store maps a page of entities to a page of models. The models must keep the entities' cursors, or the
    // next page read from a model's cursor would not be the next page.
    [TestMethod]
    public void MappedItems_KeepTheirRowsCursors_AndLeaveOutTheRowsMappedToNothing()
    {
        var paging = new PagingArguments(4) { EnableRelativeCursors = true };
        var page = Read(Rows, paging);

        var mapped = page.MapItems(paging, row => row == 40 ? null : $"row {row}");

        Assert.AreSequenceEqual(["row 20", "row 60", "row 80"], [.. mapped]);
        Assert.AreEqual(page.CreateCursor(page.Entries[3]), mapped.CreateCursor(mapped.Entries[^1]));
        Assert.AreEqual(page.CreateCursor(page.Entries[3], 1), mapped.CreateCursor(mapped.Entries[^1], 1));
        Assert.AreEqual(page.Index, mapped.Index);
        Assert.AreEqual(page.TotalCount, mapped.TotalCount);
    }
}
