using Lembos.Platform.Worker.Tools.Execution;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>A tool's work stopped by its worker going away, told apart from one that failed (ADR012).</summary>
[TestClass]
public class ToolInterruptionTests
{
    // Why: a worker restarted mid-apply failed the run as though its tool had — "Worker is shutting down and this
    // activity did not complete in time" — and it waited for a person though nothing about it had gone wrong.
    [TestMethod]
    public void AWorkerShuttingDown_IsAnInterruption_HoweverItIsReported()
    {
        Assert.IsTrue(ToolInterruption.Is(
            new ApplicationFailureException(ToolInterruption.Reason, errorType: ToolInterruption.ErrorType)));
        Assert.IsTrue(ToolInterruption.Is(
            new InvalidOperationException("activity failed",
                new ApplicationFailureException("Worker is shutting down and this activity did not complete in time"))));
    }

    // Why: an activity reports the interruption only once its tool has stopped, so waiting out the tool's grace again
    // held a restarted worker's run for six minutes with nothing left to stop. A missed heartbeat or a closed shutdown
    // window says nothing of the tool, which may still hold its state lock, so those wait the grace out.
    [TestMethod]
    public void TheNextTry_WaitsForTheTool_OnlyWhereTheActivityCouldNotSayItHadStopped()
    {
        Assert.AreEqual(ToolInterruption.RetryAfterReported, ToolInterruption.RetryDelay(
            new InvalidOperationException("activity failed",
                new ApplicationFailureException(ToolInterruption.Reason, errorType: ToolInterruption.ErrorType))));
        Assert.AreEqual(ToolInterruption.RetryAfter, ToolInterruption.RetryDelay(
            new InvalidOperationException("activity failed",
                new ApplicationFailureException("Worker is shutting down and this activity did not complete in time"))));
        Assert.IsLessThan(ToolInterruption.RetryAfter, ToolInterruption.RetryAfterReported);
    }

    // Why: a failed plan or apply fails for a reason that will recur, and running it again spends the evidence —
    // only an interruption is taken up again.
    [TestMethod]
    public void AToolThatFailed_IsNotAnInterruption()
    {
        Assert.IsFalse(ToolInterruption.Is(new ApplicationFailureException("terraform apply failed")));
        Assert.IsFalse(ToolInterruption.Is(new InvalidOperationException("Error: creating ElastiCache Replication Group")));
    }
}
