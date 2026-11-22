using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// When a release is taken for gone, or for not installed yet (ADR012): only when helm says it cannot find one.
/// </summary>
/// <remarks>
/// A release taken for gone has nothing to uninstall, so its teardown skips the uninstall and ends the instance; one not
/// installed yet is diffed from nothing, as a first install.
/// </remarks>
[TestClass]
public class ReleaseRemovalTests
{
    // Why: helm fails both when it cannot find a release and when it cannot reach the cluster. Read alike, a teardown of
    // an unreachable cluster would end the instance while what the release installed still runs.
    [TestMethod]
    public void OnlyAReleaseHelmCannotFind_IsTakenForGone()
    {
        Assert.IsTrue(HelmExecutor.IsMissing(new HelmResult(1, string.Empty, "Error: release: not found")));
        Assert.IsFalse(HelmExecutor.IsMissing(
            new HelmResult(1, string.Empty, "Error: Kubernetes cluster unreachable: connection refused")));
        Assert.IsFalse(HelmExecutor.IsMissing(new HelmResult(0, "apiVersion: v1", string.Empty)));
    }

    // Why: a diff starts from what the release installed. Started from nothing because the cluster could not be reached,
    // it planned every object as new over a release that stood there, and an approver would have agreed to that plan.
    [TestMethod]
    public void ADiff_StartsFromNothingOnlyForAFirstInstall()
    {
        Assert.AreEqual("apiVersion: v1", HelmExecutor.InstalledManifest(new HelmResult(0, "apiVersion: v1", string.Empty)));
        Assert.AreEqual(string.Empty, HelmExecutor.InstalledManifest(new HelmResult(1, string.Empty, "Error: release: not found")));
        Assert.ThrowsExactly<InvalidOperationException>(() => HelmExecutor.InstalledManifest(
            new HelmResult(1, string.Empty, "Error: Kubernetes cluster unreachable: connection refused")));
    }
}
