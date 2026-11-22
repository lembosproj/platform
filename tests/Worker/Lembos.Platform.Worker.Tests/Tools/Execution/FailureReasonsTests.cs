using Lembos.Core.Execution;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Why a run failed, as a reader is shown it — on the run, its step, and the release that carried it.
/// </summary>
[TestClass]
public class FailureReasonsTests
{
    // Why: the tool's colours travelled as text — a release page printed \x1B[0m\x1B[1m beside half a plan.
    [TestMethod]
    public void TerminalEscapes_AreTakenOut()
    {
        var reason = FailureReasons.Clean("\u001b[31m╷\u001b[0m\n\u001b[31m│\u001b[0m \u001b[1m\u001b[31mError: \u001b[0m\u001b[0m\u001b[1mInvalid template interpolation value\u001b[0m");

        Assert.AreEqual("Error: Invalid template interpolation value", reason);
    }

    // Why: the reason was the transcript's tail, so it opened on plan output; what a reader acts on starts where the
    // tool says what went wrong, and the plan before it is the transcript's to keep.
    [TestMethod]
    public void AReason_StartsWhereTheToolSaysWhatWentWrong()
    {
        var transcript = string.Join('\n',
            "  + \"lembos.dev/stamp\" = \"default\"",
            "Plan: 3 to add, 0 to change, 0 to destroy.",
            "╷",
            "│ Error: Invalid template interpolation value",
            "│",
            "│   on main.tf line 51, in resource \"aws_secretsmanager_secret_version\" \"connection\":",
            "│ The expression result is null.",
            "╵");

        var reason = FailureReasons.Clean(transcript);

        Assert.AreEqual(
            "Error: Invalid template interpolation value\n\n  on main.tf line 51, in resource \"aws_secretsmanager_secret_version\" \"connection\":\nThe expression result is null.",
            reason);
    }

    // Why: the fail commands accept a thousand characters, and one refused left the run looking as though it still ran.
    [TestMethod]
    public void ALongReason_IsShortenedOnALine_WithinTheLimit()
    {
        var reason = FailureReasons.Clean(string.Join('\n', Enumerable.Range(1, 200).Select(line => $"Error: line {line}")), 100);

        Assert.IsLessThanOrEqualTo(100, reason.Length);
        Assert.EndsWith("…", reason);
    }

    // Why: a run that failed without output still needs a reason somebody can read.
    [TestMethod]
    public void NothingSaid_ReadsAsSuch()
    {
        Assert.AreEqual("The step failed without saying why.", FailureReasons.Clean("\u001b[0m\n  \n"));
    }
}
