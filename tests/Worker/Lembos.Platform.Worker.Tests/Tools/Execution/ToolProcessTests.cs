using System.Diagnostics;
using Lembos.Platform.Worker.Tools.Execution;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Stopping a tool when its run is cancelled (ADR012): interrupted rather than abandoned, given time to
/// stop, and killed only when it will not — with what it printed kept either way.
/// </summary>
/// <remarks>
/// Driven against a real shell rather than a fake, because what is under test is the signal and the wait:
/// a fake would prove the code calls the thing it calls, not that a process handling SIGINT gets to finish.
/// </remarks>
[TestClass]
public class ToolProcessTests
{
    private static ProcessStartInfo Shell(string script) =>
        new("/bin/sh") { ArgumentList = { "-c", script } };

    private static void SkipOnWindows()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("SIGINT is how a tool is interrupted, and Windows has no equivalent.");
    }

    [TestMethod]
    public async Task ACommandThatFinishesReportsBothStreams()
    {
        SkipOnWindows();

        var result = await ToolProcess.RunAsync(
            Shell("echo planned; echo warned >&2; exit 2"), null, TimeSpan.FromSeconds(5),
            NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(2, result.ExitCode);
        Assert.Contains("planned", result.Output);
        Assert.Contains("warned", result.Error);
    }

    // Why: the property the whole cancel rests on. Terraform handles SIGINT by finishing what it has in
    // flight and writing its state; a tool that is simply abandoned or killed never gets there, and what it
    // printed up to then used to be thrown away with the process.
    [TestMethod]
    public async Task ACancelledToolIsInterruptedGivenTimeToFinishAndItsTranscriptKept()
    {
        SkipOnWindows();

        using var cancel = new CancellationTokenSource();
        var lines = new List<string>();

        var running = ToolProcess.RunAsync(
            Shell("trap 'echo writing state; exit 130' INT; echo applying; while true; do sleep 0.1; done"),
            line =>
            {
                lock (lines) lines.Add(line);
                if (line == "applying") cancel.Cancel();
            },
            TimeSpan.FromSeconds(10),
            NullLogger.Instance,
            cancel.Token);

        var stopped = await Assert.ThrowsExactlyAsync<ToolInterruptedException>(() => running);

        Assert.IsFalse(stopped.Killed, "A tool that handled the interrupt must not be reported as killed.");
        Assert.Contains("applying", stopped.Transcript);
        Assert.Contains("writing state", stopped.Transcript);
    }

    // Why: a tool that ignores the interrupt must not hold the activity open for ever — and it has to be
    // reported as killed, because what it left behind is no longer known.
    [TestMethod]
    public async Task AToolThatIgnoresTheInterruptIsKilledAfterItsGracePeriod()
    {
        SkipOnWindows();

        using var cancel = new CancellationTokenSource();

        var running = ToolProcess.RunAsync(
            Shell("trap '' INT; echo stubborn; while true; do sleep 0.1; done"),
            line =>
            {
                if (line == "stubborn") cancel.Cancel();
            },
            TimeSpan.FromMilliseconds(500),
            NullLogger.Instance,
            cancel.Token);

        var stopped = await Assert.ThrowsExactlyAsync<ToolInterruptedException>(() => running);

        Assert.IsTrue(stopped.Killed);
        Assert.Contains("stubborn", stopped.Transcript);
    }

    // Why: everything above the runner already treats a cancelled token as the way out. The richer exception
    // has to still be one, or the paths that catch OperationCanceledException stop catching it.
    [TestMethod]
    public void AnInterruptionIsStillACancellation()
    {
        var interrupted = new ToolInterruptedException("partial", killed: false, CancellationToken.None);

        Assert.IsInstanceOfType<OperationCanceledException>(interrupted);
    }
}
