using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// What a run does about a release an interrupted run left pending (ADR012).
/// </summary>
/// <remarks>
/// A release in <c>pending-*</c> refuses every later upgrade, so the next rollout after a cancel failed until
/// somebody intervened by hand. Recovery is the next run doing that intervention, visibly — and the decision it
/// makes is the part worth pinning, because the wrong one takes a release away.
/// </remarks>
[TestClass]
public class HelmRecoveryReportTests
{
    private static string Status(string status, int version) =>
        $$"""{"name":"orders","info":{"status":"{{status}}"},"version":{{version}}}""";

    // Why: the ordinary case must never be touched. Anything but a pending release upgrades as it is.
    [TestMethod]
    [DataRow("deployed")]
    [DataRow("failed")]
    [DataRow("superseded")]
    public void AReleaseThatIsNotPendingNeedsNothing(string status)
    {
        Assert.IsNull(HelmRecoveryReport.From(Status(status, 3), "[]"));
    }

    // Why: an interrupted upgrade leaves the previous revision deployed; that is what was serving, and what
    // the release goes back to.
    [TestMethod]
    public void AnInterruptedUpgradeRollsBackToTheLastRevisionThatWasServing()
    {
        const string history = """
            [
              {"revision":1,"status":"superseded"},
              {"revision":2,"status":"deployed"},
              {"revision":3,"status":"pending-upgrade"}
            ]
            """;

        var recovery = HelmRecoveryReport.From(Status("pending-upgrade", 3), history);

        Assert.IsNotNull(recovery);
        Assert.AreEqual(2, recovery.RollbackTo);
        Assert.Contains("revision 2", recovery.Describe("orders"));
    }

    // Why: a failed revision never served, so it is not somewhere to go back to.
    [TestMethod]
    public void AFailedRevisionIsNotReturnedTo()
    {
        const string history = """
            [
              {"revision":1,"status":"superseded"},
              {"revision":2,"status":"failed"},
              {"revision":3,"status":"pending-upgrade"}
            ]
            """;

        Assert.AreEqual(1, HelmRecoveryReport.From(Status("pending-upgrade", 3), history)!.RollbackTo);
    }

    // Why: a first install that was interrupted has nothing to return to — it never served anything, so
    // taking it away loses nothing and is the only way it can be installed again.
    [TestMethod]
    public void AnInterruptedFirstInstallIsUninstalled()
    {
        var recovery = HelmRecoveryReport.From(
            Status("pending-install", 1), """[{"revision":1,"status":"pending-install"}]""");

        Assert.IsNotNull(recovery);
        Assert.IsNull(recovery.RollbackTo);
        Assert.Contains("Uninstalling", recovery.Describe("orders"));
    }

    // Why: a plan held for a person changes nothing, recovery included. It says what the apply will do.
    [TestMethod]
    public void APlanOnlySaysWhatTheApplyWillDo()
    {
        var recovery = HelmRecoveryReport.From(
            Status("pending-upgrade", 2), """[{"revision":1,"status":"deployed"}]""");

        Assert.Contains("Nothing is changed while planning", recovery!.Defer("orders"));
    }

    // Why: a preview has no apply half. Telling its reader that the apply will put the release right would promise
    // something no part of the preview does.
    [TestMethod]
    public void APreview_SaysItLeavesTheReleaseAsItIs()
    {
        var recovery = HelmRecoveryReport.From(
            Status("pending-upgrade", 2), """[{"revision":1,"status":"deployed"}]""");

        var said = recovery!.Defer("orders", preview: true);

        Assert.Contains("A preview changes nothing", said);
        Assert.DoesNotContain("rolls it back to revision", said);
    }

    // Why: a document that will not parse is not a reason to take a release away.
    [TestMethod]
    public void AnUnreadableStatusRecoversNothing()
    {
        Assert.IsNull(HelmRecoveryReport.From("not json", "[]"));
    }
}
