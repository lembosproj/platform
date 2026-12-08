using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The rows of one kind in a list of several kinds, read block by block by cursor, as far as a page needs them.
/// </summary>
[TestClass]
public class KindRowsTests
{
    private const int BlockSize = 4;

    /// <summary>Every cursor a read was asked for, in order.</summary>
    private readonly List<string> _reads = [];

    /// <summary>Rows 0 to 9, read in blocks of four: the block after <c>after-n</c> is block n.</summary>
    private Task<(string? Error, IReadOnlyList<int>? Nodes, IPageLinks? PageInfo)> ReadAfter(string cursor)
    {
        _reads.Add(cursor);
        var block = int.Parse(cursor["after-".Length..]);
        var first = (block - 1) * BlockSize;
        IReadOnlyList<int> rows = [.. Enumerable.Range(first, Math.Min(BlockSize, 10 - first))];
        int[] next = first + BlockSize < 10 ? [block + 1] : [];

        return Task.FromResult<(string?, IReadOnlyList<int>?, IPageLinks?)>((null, rows, PageInfos.Around([], next)));
    }

    private static KindRows<int> FirstBlockRead() => new([0, 1, 2, 3], PageInfos.Around([], [2, 3]));

    [TestMethod]
    public async Task ASliceInTheFirstBlock_ReadsNothingMore()
    {
        // Given
        var kind = FirstBlockRead();

        // When
        var (error, rows) = await kind.SliceAsync(1, 2, ReadAfter);

        // Then
        Assert.IsNull(error);
        Assert.AreSequenceEqual([1, 2], [.. rows]);
        Assert.IsEmpty(_reads);
    }

    // Why: a cursor names a row, not a place. Row 9 is reached through the blocks before it, each read after the
    // cursor the block before named, or the slice would hold rows from somewhere else in the list.
    [TestMethod]
    public async Task AFarSlice_ReadsTheBlocksBeforeIt_InOrder()
    {
        // Given
        var kind = FirstBlockRead();

        // When
        var (error, rows) = await kind.SliceAsync(7, 3, ReadAfter);

        // Then
        Assert.IsNull(error);
        Assert.AreSequenceEqual([7, 8, 9], [.. rows]);
        Assert.AreSequenceEqual(["after-2", "after-3"], _reads);
    }

    [TestMethod]
    public async Task GoingBack_ReadsNothingAgain()
    {
        // Given
        var kind = FirstBlockRead();
        await kind.SliceAsync(7, 3, ReadAfter);
        _reads.Clear();

        // When
        var (_, rows) = await kind.SliceAsync(4, 2, ReadAfter);

        // Then
        Assert.AreSequenceEqual([4, 5], [.. rows]);
        Assert.IsEmpty(_reads);
    }

    [TestMethod]
    public async Task AKindWithNoMoreRows_GivesWhatItHas()
    {
        // Given
        var kind = new KindRows<int>([0, 1], PageInfos.Around([], []));

        // When
        var (error, rows) = await kind.SliceAsync(1, 5, ReadAfter);

        // Then
        Assert.IsNull(error);
        Assert.AreSequenceEqual([1], [.. rows]);
        Assert.IsEmpty(_reads);
    }

    // Why: rows read before the failure would make a page that looks whole and is not.
    [TestMethod]
    public async Task AFailedRead_GivesTheError_AndNoRows()
    {
        // Given
        var kind = FirstBlockRead();

        // When
        var (error, rows) = await kind.SliceAsync(5, 2, _ => Task.FromResult<(string?, IReadOnlyList<int>?, IPageLinks?)>(
            ("The Orchestrator is unavailable.", null, null)));

        // Then
        Assert.AreEqual("The Orchestrator is unavailable.", error);
        Assert.IsEmpty(rows);
    }
}
