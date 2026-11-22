using Lembos.Platform.Worker.Tests.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>OpenTofu's releases are checked against OpenTofu's own release key, as HashiCorp's are against HashiCorp's.</summary>
[TestClass]
public class OpenTofuReleasesTests
{
    // Why: the trust anchor. The key travels with the assembly rather than being fetched, and this is what stops a quiet
    // swap of the file: the fingerprint OpenTofu's own installer pins is the one the embedded copy must carry.
    [TestMethod]
    public void TheEmbeddedReleaseKey_IsOpenTofus()
    {
        var fingerprints = OpenTofuReleases.TrustedKeys.GetKeyRings()
            .Cast<PgpPublicKeyRing>()
            .Select(ring => Convert.ToHexString(ring.GetPublicKey().GetFingerprint()))
            .ToList();

        Assert.HasCount(1, fingerprints, "The embedded key file should carry exactly one key ring.");
        Assert.AreEqual(OpenTofuReleases.ReleaseKeyFingerprint, fingerprints[0]);
    }

    // Why: one key per publisher. HashiCorp's key accepting OpenTofu's checksums, or the other way round, would let a
    // file one of them signed pass as the other's release.
    [TestMethod]
    public void OpenTofusChecksums_AreRefusedUnderHashiCorpsKey()
    {
        var version = TestedToolchains.OpenTofu[0];
        var sums = TestedToolchains.Recorded(TestedToolchains.OpenTofuSums(version));
        var signature = TestedToolchains.Recorded($"{TestedToolchains.OpenTofuSums(version)}.gpgsig");
        var archive = ToolchainProvisioner.OpenTofuArchiveName(version, "linux", "amd64");

        var refused = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.SignedChecksum(archive, sums, signature, HashiCorpReleases.TrustedKeys));

        Assert.Contains("HashiCorp's release key", refused.Message);
    }

    // Why: a recorded checksum file edited by a byte must not pass as the one OpenTofu signed.
    [TestMethod]
    public void AChecksumFileChangedAfterSigning_IsRefused()
    {
        var version = TestedToolchains.OpenTofu[0];
        var sums = TestedToolchains.Recorded(TestedToolchains.OpenTofuSums(version));
        var signature = TestedToolchains.Recorded($"{TestedToolchains.OpenTofuSums(version)}.gpgsig");
        sums[0] = sums[0] == (byte)'0' ? (byte)'1' : (byte)'0';

        var refused = Assert.ThrowsExactly<InvalidOperationException>(() => OpenTofuReleases.SignedChecksum(
            ToolchainProvisioner.OpenTofuArchiveName(version, "linux", "amd64"), sums, signature, OpenTofuReleases.TrustedKeys));

        Assert.Contains("OpenTofu's release key", refused.Message);
    }

    // Why: the URLs the fetch asks for are where OpenTofu's GitHub release keeps its files, under the tag with its v.
    [TestMethod]
    public void AReleasesFiles_AreAskedForUnderItsTag()
    {
        Assert.AreEqual(
            "https://github.com/opentofu/opentofu/releases/download/v1.13.9/tofu_1.13.9_linux_amd64.zip",
            OpenTofuReleases.ReleaseUrl("1.13.9", ToolchainProvisioner.OpenTofuArchiveName("1.13.9", "linux", "amd64")));
        Assert.AreEqual("tofu_1.13.9_SHA256SUMS", OpenTofuReleases.SumsName("v1.13.9"));
    }
}
