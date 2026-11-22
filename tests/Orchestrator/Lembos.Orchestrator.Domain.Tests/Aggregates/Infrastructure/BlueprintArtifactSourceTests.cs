using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

[TestClass]
public class BlueprintArtifactSourceTests
{
    [TestMethod]
    public void EachType_RefusesASourceWithoutWhatItNeeds()
    {
        // When
        Action[] missing =
        [
            () => _ = new GitSource(" ", "main"),
            () => _ = new GitSource("https://github.com/acme/infra", ""),
            () => _ = new OciSource("", "acme/web", "1.0.0"),
            () => _ = new OciSource("ghcr.io", " ", "1.0.0"),
            () => _ = new OciSource("ghcr.io", "acme/web", "")
        ];

        // Then
        foreach (var source in missing)
            Assert.ThrowsExactly<OrchestratorDomainException>(source);
    }

    // Why: git writes an SSH address in the SCP form, with no scheme. Refusing what is not a URL must not refuse that.
    [TestMethod]
    public void AGitSource_TakesAUrlOrTheScpForm_AndNothingElse()
    {
        // When
        var https = new GitSource("https://github.com/acme/infra", "main");
        var scp = new GitSource("git@github.com:acme/infra", "main");
        Action word = () => _ = new GitSource("acme-infra", "main");

        // Then
        Assert.AreEqual("https://github.com/acme/infra", https.Address);
        Assert.AreEqual("git@github.com:acme/infra", scp.Address);
        Assert.Contains("is not a repository URL", Assert.ThrowsExactly<OrchestratorDomainException>(word).Message);
    }

    // Why: the address is what a credential's prefix is matched against. An OCI source's must name the package, or a
    // prefix written for one organisation's packages would match every package in the registry.
    [TestMethod]
    public void TheAddress_IsTheRepository_OrTheRegistryAndPackage()
    {
        // When
        var git = new GitSource("https://github.com/acme/infra", "v1.4.0");
        var oci = new OciSource("oci://ghcr.io/acme/", "/charts/web", "2.3.0");

        // Then
        Assert.AreEqual("https://github.com/acme/infra", git.Address);
        Assert.AreEqual("oci://ghcr.io/acme/charts/web", oci.Address);
    }

    [TestMethod]
    public void AnEmptyPathOrDigest_IsNone_AndAGivenOneIsTrimmed()
    {
        // When
        var source = new OciSource(" ghcr.io ", "acme/web", " 2.3.0 ", path: " ", digest: " sha256:abc ");

        // Then
        Assert.AreEqual("ghcr.io", source.Registry);
        Assert.AreEqual("2.3.0", source.Tag);
        Assert.IsNull(source.Path);
        Assert.AreEqual("sha256:abc", source.Digest);
    }

    // Why: a version's content hash reads the coordinate. One that left the digest out would call a version unchanged
    // after its pin moved to other bytes.
    [TestMethod]
    public void WithDigest_PinsTheSameSource_AndTheCoordinateSaysSo()
    {
        // Given
        var source = new GitSource("https://github.com/acme/infra", "main", "modules/network");

        // When
        var pinned = source.WithDigest("0f1e2d3c");

        // Then
        Assert.AreEqual(new GitSource("https://github.com/acme/infra", "main", "modules/network", "0f1e2d3c"), pinned);
        Assert.AreEqual("Git:https://github.com/acme/infra//modules/network#main@0f1e2d3c", pinned.ToString());
        Assert.AreNotEqual(source.ToString(), pinned.ToString());
    }

    [TestMethod]
    public void TwoTypes_AtTheSameAddress_AreNotTheSameSource() =>
        Assert.AreNotEqual<BlueprintArtifactSource>(
            new GitSource("https://registry.example.test/acme/web", "1.0.0"),
            new OciSource("https://registry.example.test", "acme/web", "1.0.0"));
}
