using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows.Releases;

/// <summary>What a release is called: its subject, the version it ships and its revision, for a resource and a component alike.</summary>
[TestClass]
public class ReleaseNameResolverTests
{
    // Why: a resource's release and a component's come into one environment's list. Named two ways — one by its version,
    // one by the time it was made without its component — a reader could not tell whose a release was.
    [TestMethod]
    public void AReleaseIsNamedBy_ItsSubject_ItsVersion_AndItsRevision()
    {
        Assert.AreEqual("checkout/orders-db-1-4-0-r1", ReleaseNameResolver.NameOf(QualifiedName.Parse("checkout/orders-db"), "1.4.0").ToString());
        Assert.AreEqual("checkout/web-v2-r3", ReleaseNameResolver.NameOf(QualifiedName.Parse("checkout/web"), "v2", revision: 3).ToString());
    }

    [TestMethod]
    public void ABuildIsNamedByItsTag_OrTheStartOfItsDigest()
    {
        Assert.AreEqual("1.4.2", ReleaseNameResolver.VersionOf("1.4.2", "sha256:0123456789abcdef"));
        Assert.AreEqual("0123456789ab", ReleaseNameResolver.VersionOf(null, "sha256:0123456789abcdef"));
        Assert.AreEqual("abc", ReleaseNameResolver.VersionOf(null, "sha256:abc"));
    }

    // Why: a name has a limit. Cut at the end, a long subject's release would lose its version and revision, which are
    // what tell two of its releases apart.
    [TestMethod]
    public void ALongSubject_IsCutShort_NeverItsVersionOrRevision()
    {
        var name = ReleaseNameResolver.NameOf(QualifiedName.Parse($"checkout/{new string('a', 60)}"), "1.4.0", revision: 12);

        Assert.IsLessThanOrEqualTo(63, name.Name.Length);
        Assert.EndsWith("-1-4-0-r12", name.Name);
    }
}
