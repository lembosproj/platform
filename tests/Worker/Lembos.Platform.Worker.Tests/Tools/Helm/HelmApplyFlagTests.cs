using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>How helm is told to apply, by the helm version a blueprint pins.</summary>
[TestClass]
public class HelmApplyFlagTests
{
    // Why: helm 4 applies server-side by default, and an upgrade over a field another manager owns — a replica count
    // an autoscaler set — then fails, its rollback with it, leaving the release failed. Helm 3 has no such flag, and
    // would refuse an upgrade that passed it.
    [TestMethod]
    [DataRow("3.16.2", new string[0])]
    [DataRow("v3.22.1", new string[0])]
    [DataRow("4.0.0", new[] { "--server-side=false" })]
    [DataRow("v4.3.1-rc.1", new[] { "--server-side=false" })]
    public void TheApplyFlags_FollowTheHelmVersion(string version, string[] flags) =>
        CollectionAssert.AreEqual(flags, HelmCli.ApplyFlagsFor(version).ToArray());
}
