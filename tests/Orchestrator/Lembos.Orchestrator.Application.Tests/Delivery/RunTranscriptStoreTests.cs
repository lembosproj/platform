using System.Collections.Concurrent;
using System.Text;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The transcript store (ADR013), on a volume and in a bucket's layout: what goes in by chunk comes out by range,
/// once, encrypted where it is kept.
/// </summary>
[TestClass]
public class RunTranscriptStoreTests
{
    private const string Disk = "disk";
    private const string Bucket = "bucket";

    private TranscriptFolder _folder = null!;
    private MemoryObjects _bucket = null!;

    private static readonly Guid RunId = Guid.CreateVersion7();

    [TestInitialize]
    public void Setup()
    {
        _folder = new TranscriptFolder();
        _bucket = new MemoryObjects();
    }

    [TestCleanup]
    public void Cleanup() => _folder.Dispose();

    private TranscriptStore Store(string where) =>
        where == Disk
            ? _folder.Store()
            : _folder.Over(_bucket, new TranscriptsConfig { S3 = { Prefix = "transcripts/" } });

    private static TranscriptChunk Chunk(Guid stepId, int sequence, string text, int attempt = 1) =>
        new(RunId, stepId, attempt, sequence, text);

    // Why: the chunks are the transcript. Read in the order they were printed — by attempt, then sequence — whatever
    // order they arrived in, and a chunk sent twice is not printed twice.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task ChunksReadBackInOrder_AndASecondCopyIsKeptOnce(string where)
    {
        // Given
        var store = Store(where);
        var step = Guid.CreateVersion7();

        // When
        await store.AppendAsync(Chunk(step, 2, "second\n"));
        await store.AppendAsync(Chunk(step, 1, "first\n"));
        await store.AppendAsync(Chunk(step, 1, "first\n"));
        await store.AppendAsync(Chunk(step, 1, "retried\n", attempt: 2));

        // Then
        var read = await store.ReadAsync(step, null, 0, 1024);
        Assert.AreEqual("first\nsecond\nretried\n", read.Text);
        Assert.AreEqual(3, read.TotalLines);
        Assert.IsFalse(read.IsComplete);
        Assert.AreEqual(new TranscriptPosition(2, 1), read.Through, "A running read names the last chunk it covers.");
    }

    // Why: sealing is what makes the chunks the step's transcript. The totals and digest describe the text itself,
    // and a seal retried after its command failed is the same seal rather than a second set of segments.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task Sealing_DescribesTheText_ReadsBackByRange_AndIsTheSameTheSecondTime(string where)
    {
        // Given
        var store = Store(where);
        var step = Guid.CreateVersion7();
        await store.AppendAsync(Chunk(step, 1, "Plan: 1 to add\n"));
        await store.AppendAsync(Chunk(step, 2, "Apply complete!"));

        // When
        var seal = await store.SealAsync(step, fallback: "not used");
        var again = await store.SealAsync(step, fallback: "not used");

        // Then
        Assert.IsNotNull(seal);
        Assert.AreEqual(seal, again);
        Assert.AreEqual(Encoding.UTF8.GetByteCount("Plan: 1 to add\nApply complete!"), seal.Bytes);
        Assert.AreEqual(2, seal.Lines);
        Assert.StartsWith("sha256:", seal.Digest);

        var tail = await store.ReadAsync(step, seal, null, 20);
        Assert.AreEqual("Apply complete!", tail.Text, "A read from the end opens on a whole line.");
        Assert.AreEqual(2, tail.FirstLine);
        Assert.IsTrue(tail.IsComplete);
        Assert.IsNull(tail.Through);

        var running = await store.ReadAsync(step, null, 0, 1024);
        Assert.AreEqual(0, running.TotalBytes, "The chunks go once they are the sealed transcript.");
    }

    // Why: a phase whose tool streams nothing — Terraform's outputs, a completion written without a phase — still
    // has something to say, and the executor's own account of it is what the step keeps.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task NothingStreamed_SealsTheFallback_AndNothingAtAllSealsNothing(string where)
    {
        var store = Store(where);

        var fallback = await store.SealAsync(Guid.CreateVersion7(), "Read 3 output(s).");
        var nothing = await store.SealAsync(Guid.CreateVersion7(), null);

        Assert.AreEqual(17, fallback?.Bytes);
        Assert.IsNull(nothing);
    }

    // Why: a range is asked for in bytes, and a byte offset can land inside a character. Half of one renders as a
    // replacement glyph at the edge of every page of a transcript that prints anything but ASCII.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task ARangeNeverCutsACharacter(string where)
    {
        // Given — "é" is two bytes, so byte 1 is inside it.
        var store = Store(where);
        var step = Guid.CreateVersion7();
        await store.AppendAsync(Chunk(step, 1, "éa"));
        var seal = (await store.SealAsync(step, null))!;

        // When
        var read = await store.ReadAsync(step, seal, 1, 2);

        // Then
        Assert.AreEqual("a", read.Text);
        Assert.AreEqual(2, read.Offset);
    }

    // Why: a megabyte segment boundary must not be visible to a reader: a range across two segments reads as one.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task ARangeAcrossSegmentsReadsAsOne(string where)
    {
        // Given
        var store = Store(where);
        var step = Guid.CreateVersion7();
        var line = new string('x', 1023) + "\n";

        for (var sequence = 1; sequence <= 1100; sequence++)
            await store.AppendAsync(Chunk(step, sequence, line));

        var seal = (await store.SealAsync(step, null))!;

        // When
        var across = await store.ReadAsync(step, seal, TranscriptStore.SegmentBytes - 512, 1024);

        // Then
        Assert.AreEqual(1100 * 1024L, seal.Bytes);
        Assert.AreEqual(1024, across.Length);
        Assert.AreEqual(line[^512..] + line[..512], across.Text);
    }

    // Why: a transcript carries whatever a tool printed, so read access on the volume or the bucket must not be read
    // access on that.
    [TestMethod]
    public async Task WhatIsKeptOnDiskIsEncrypted()
    {
        // Given
        var store = Store(Disk);
        var step = Guid.CreateVersion7();
        await store.AppendAsync(Chunk(step, 1, "password=hunter2\n"));
        await store.SealAsync(step, null);

        // Then
        var kept = Directory.EnumerateFiles(_folder.Root, "*", SearchOption.AllDirectories)
            .Select(File.ReadAllBytes)
            .Select(Encoding.UTF8.GetString);

        Assert.IsFalse(kept.Any(text => text.Contains("hunter2")));
    }

    // Why: retention keeps the beginning, which says what ran, and the end, which says how it ended.
    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task AnExcerptKeepsTheFirstAndLastLines(string where)
    {
        // Given
        var store = Store(where);
        var step = Guid.CreateVersion7();

        for (var sequence = 1; sequence <= 5000; sequence++)
            await store.AppendAsync(Chunk(step, sequence, $"line {sequence}\n"));

        var seal = (await store.SealAsync(step, null))!;

        // When
        var excerpt = await store.ExcerptAsync(step, seal);

        // Then
        Assert.StartsWith("line 1\n", excerpt.Head);
        Assert.EndsWith("line 5000\n", excerpt.Tail);
        Assert.DoesNotContain("line 2500\n", excerpt.Head + excerpt.Tail);
    }

    [TestMethod]
    [DataRow(Disk)]
    [DataRow(Bucket)]
    public async Task DiscardingLeavesNothingToRead(string where)
    {
        var store = Store(where);
        var step = Guid.CreateVersion7();
        await store.AppendAsync(Chunk(step, 1, "gone\n"));
        var seal = (await store.SealAsync(step, null))!;

        await store.DiscardAsync(step, seal.Reference);

        Assert.AreEqual(0, (await store.ReadAsync(step, null, 0, 1024)).TotalBytes);
        Assert.IsEmpty(await _bucket.ListAsync(_bucket.Location, string.Empty, CancellationToken.None));
    }

    // Why: a bucket that refuses the sealed transcript must not stop the step closing — a run whose step could not be
    // closed reads as still going. The chunks stay, and are read as they arrived.
    [TestMethod]
    public async Task AStoreThatRefusesTheSeal_LeavesTheChunks()
    {
        // Given
        var store = Store(Bucket);
        var step = Guid.CreateVersion7();
        await store.AppendAsync(Chunk(step, 1, "still here\n"));
        _bucket.RefuseWrites = true;

        // When
        var seal = await store.SealAsync(step, null);

        // Then
        Assert.IsNull(seal);
        Assert.AreEqual("still here\n", (await store.ReadAsync(step, null, 0, 1024)).Text);
    }

    /// <summary>A bucket in memory, with S3's semantics where they matter: whole-object writes and prefix listing.</summary>
    private sealed class MemoryObjects : ITranscriptObjects
    {
        private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

        public bool RefuseWrites { get; set; }

        public string Scheme => "s3";

        public string Location => "transcripts-test";

        public Task PutAsync(string key, byte[] content, CancellationToken ct)
        {
            if (RefuseWrites && !key.Contains("/chunks/", StringComparison.Ordinal))
                throw new InvalidOperationException("The bucket is unavailable.");

            _objects[key] = content;
            return Task.CompletedTask;
        }

        public Task<byte[]?> GetAsync(string location, string key, CancellationToken ct) =>
            Task.FromResult(_objects.GetValueOrDefault(key));

        public Task<IReadOnlyList<string>> ListAsync(string location, string prefix, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(
                [.. _objects.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal))]);

        public Task DeleteAsync(string location, string prefix, CancellationToken ct)
        {
            foreach (var key in _objects.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)))
                _objects.TryRemove(key, out _);

            return Task.CompletedTask;
        }
    }
}
