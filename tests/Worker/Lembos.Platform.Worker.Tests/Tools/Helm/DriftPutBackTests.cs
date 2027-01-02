using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// What a chart's redeploy adds to its diff: what changed in the cluster, which the two manifests cannot show
/// (ADR012).
/// </summary>
[TestClass]
public sealed class DriftPutBackTests
{
    private const string Web = "shop/Deployment/web";
    private const string Service = "shop/Service/web";

    private static readonly DiffFindings Unchanged = new(false, 0, "manifest", [], 0);

    private static DriftedResource Changed(string address, params string[] fields) => new(address, DriftChange.Changed, fields);

    private static DiffFindings Added(DiffFindings difference, params DriftedResource[] drifted) =>
        DriftPutBack.Add(difference, DriftPutBack.Of(new DriftFindings(drifted), difference));

    // Why: one version renders one manifest, so the diff alone finds nothing and the upgrade is skipped. The run would
    // then succeed and leave the drift it was asked to put back.
    [TestMethod]
    public void DriftInTheCluster_IsAChange_ThoughTheManifestsAreTheSame()
    {
        var found = Added(Unchanged, Changed(Web, "/spec/replicas"), new DriftedResource(Service, DriftChange.Gone, []));

        Assert.IsTrue(found.HasChanges);
        Assert.AreEqual(2, found.ObjectsChanged);
        Assert.AreSequenceEqual(
            [(Web, ChangeAction.Update), (Service, ChangeAction.Create)],
            [.. found.Changes!.Select(change => (change.Address, change.Action))]);
        Assert.AreNotEqual(Unchanged.Fingerprint, found.Fingerprint);
    }

    [TestMethod]
    public void WithoutDrift_TheDiffIsAsItWas()
    {
        Assert.AreSame(Unchanged, Added(Unchanged));
        Assert.AreSame(Unchanged, Added(Unchanged, new DriftedResource("shop/ServiceAccount/stray", DriftChange.Extra, [])));
    }

    // Why: the apply makes the diff again and compares it with the one a person approved. Other drift must ask again,
    // and the same drift in another order must not.
    [TestMethod]
    public void TheFingerprint_FollowsWhatDrifted_AndNotItsOrder()
    {
        var approved = Added(Unchanged, Changed(Web, "/spec/replicas"), Changed(Service, "/spec/type")).Fingerprint;

        Assert.AreEqual(approved, Added(Unchanged, Changed(Service, "/spec/type"), Changed(Web, "/spec/replicas")).Fingerprint);
        Assert.AreNotEqual(approved, Added(Unchanged, Changed(Web, "/spec/replicas")).Fingerprint);
        Assert.AreNotEqual(approved, Added(Unchanged, Changed(Web, "/spec/paused"), Changed(Service, "/spec/type")).Fingerprint);
    }

    // Why: an object the upgrade changes anyway is one change, and one it deletes is not put back. Counted twice, a
    // person would approve more changes than the upgrade makes.
    [TestMethod]
    public void AnObjectTheUpgradeAlreadyChanges_IsCountedOnce_AndOneItDeletesIsNotPutBack()
    {
        var difference = new DiffFindings(
            true, 2, "manifest", [new PlannedChange(Web, ChangeAction.Update), new PlannedChange(Service, ChangeAction.Delete)]);

        var found = Added(difference, Changed(Web, "/spec/replicas"), Changed(Service, "/spec/type"));

        Assert.AreEqual(2, found.ObjectsChanged);
        Assert.AreSequenceEqual(
            [(Web, ChangeAction.Update), (Service, ChangeAction.Delete)],
            [.. found.Changes!.Select(change => (change.Address, change.Action))]);
        Assert.AreSequenceEqual(
            [$"{Web}: changed outside Lembos at /spec/replicas. It is put back."],
            [.. DriftPutBack.Lines(DriftPutBack.Of(
                new DriftFindings([Changed(Web, "/spec/replicas"), Changed(Service, "/spec/type")]), difference))]);
    }
}
