using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>The flag that rolls a failed upgrade back, by the helm version a blueprint pins.</summary>
[TestClass]
public class HelmRollbackFlagTests
{
    // Why: helm 4 deprecates --atomic for --rollback-on-failure, and helm 3 does not know the new name — one flag for
    // both would warn on one and fail the upgrade on the other.
    [TestMethod]
    [DataRow("3.16.2", "--atomic")]
    [DataRow("v3.19.0", "--atomic")]
    [DataRow("4.0.0", "--rollback-on-failure")]
    [DataRow("v4.1.0-rc.1", "--rollback-on-failure")]
    public void TheFlag_FollowsTheHelmVersion(string version, string flag) =>
        Assert.AreEqual(flag, HelmCli.RollbackFlagFor(version));
}
