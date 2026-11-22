using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A page opened mid-run reads the head of a step's transcript from the store and the tail from the stream
/// (ADR013). The join is what keeps a line from appearing twice or not at all.
/// </summary>
[TestClass]
public class TranscriptJoinTests
{
    private static readonly Guid StepId = Guid.CreateVersion7();

    private static ExecutionLogChunk Chunk(int sequence, string text, int attempt = 1) =>
        new(StepId, attempt, sequence, text, IsFinal: false);

    // Why: the stream is opened before the store is read, so the two overlap. A chunk the read already covers would
    // otherwise print twice — once from the store, once from the stream.
    [TestMethod]
    public void ALiveChunkTheReadCovers_IsNotPrintedTwice()
    {
        var join = new TranscriptJoin();

        join.Read("one\ntwo\n", firstLine: 1, through: (1, 2), isComplete: false);
        join.Live(Chunk(2, "two\n"));
        join.Live(Chunk(3, "three\n"));

        Assert.AreEqual("one\ntwo\nthree\n", join.Text);
    }

    // Why: chunks that arrive while the read is in flight are not lost, and the ones it turned out to cover are not
    // added to it.
    [TestMethod]
    public void ChunksBeforeTheRead_AreHeldAndJoinedAfterIt()
    {
        var join = new TranscriptJoin();

        join.Live(Chunk(3, "three\n"));
        join.Live(Chunk(2, "two\n"));
        join.Read("one\ntwo\n", firstLine: 1, through: (1, 2), isComplete: false);

        Assert.AreEqual("one\ntwo\nthree\n", join.Text);
    }

    // Why: a step its worker left part way through is tried again, counting from one; the second attempt's first
    // chunk follows the first attempt's last rather than being taken for one already shown.
    [TestMethod]
    public void ANewAttempt_FollowsTheLast()
    {
        var join = new TranscriptJoin();

        join.Read("interrupted\n", firstLine: 1, through: (1, 9), isComplete: false);
        join.Live(Chunk(1, "again\n", attempt: 2));

        Assert.AreEqual("interrupted\nagain\n", join.Text);
    }

    // Why: a stream that dropped and came back carried nothing of what the run printed while it was down. Joined
    // straight on, the page would show the lines either side of the gap as one, with what fell in it never shown.
    [TestMethod]
    public void ReadAgainAfterAGap_ShowsWhatTheStreamMissed()
    {
        var join = new TranscriptJoin();
        join.Read("one\n", firstLine: 1, through: (1, 1), isComplete: false);
        join.Live(Chunk(2, "two\n"));

        join.ReadAgain();
        join.Live(Chunk(5, "five\n"));

        Assert.AreEqual("one\ntwo\n", join.Text, "Until the read lands, what was shown stays.");

        join.Read("one\ntwo\nthree\nfour\n", firstLine: 1, through: (1, 4), isComplete: false);

        Assert.AreEqual("one\ntwo\nthree\nfour\nfive\n", join.Text);
    }

    [TestMethod]
    public void AFinishedTranscript_TakesNothingLive()
    {
        var join = new TranscriptJoin();

        join.Read("all of it\n", firstLine: 1, through: null, isComplete: true);
        join.Live(Chunk(5, "late\n"));

        Assert.AreEqual("all of it\n", join.Text);
    }
}
