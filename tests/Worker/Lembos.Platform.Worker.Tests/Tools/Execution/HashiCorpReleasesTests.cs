using System.Security.Cryptography;
using System.Text;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// What a Terraform download has to prove before it is unpacked.
/// </summary>
/// <remarks>
/// The signature is checked with keys made here, because HashiCorp's private key is not available to sign a
/// fixture with — and that is the point of the last test, which pins the embedded public key by fingerprint:
/// the one thing a test cannot do is also the one thing an attacker cannot.
/// </remarks>
[TestClass]
public class HashiCorpReleasesTests
{
    private const string FileName = "terraform_1.9.5_linux_amd64.zip";

    private static readonly byte[] Archive = Encoding.UTF8.GetBytes("not really a zip, but the bytes that were signed for");

    private static readonly PgpKeyPair Signer = NewKeyPair();

    private static readonly PgpPublicKeyRingBundle TrustingTheSigner =
        new([new PgpPublicKeyRing(Signer.PublicKey.GetEncoded())]);

    // Why: the trust anchor. The key travels with the assembly rather than being fetched, and this is what
    // stops a quiet swap of the file: the fingerprint HashiCorp publishes is the one the embedded copy must
    // carry, and it is checked here rather than trusted.
    [TestMethod]
    public void TheEmbeddedReleaseKey_IsHashiCorps()
    {
        var fingerprints = HashiCorpReleases.TrustedKeys.GetKeyRings()
            .Cast<PgpPublicKeyRing>()
            .Select(ring => Convert.ToHexString(ring.GetPublicKey().GetFingerprint()))
            .ToList();

        Assert.HasCount(1, fingerprints, "The embedded key file should carry exactly one key ring.");
        Assert.AreEqual(HashiCorpReleases.ReleaseKeyFingerprint, fingerprints[0]);
    }

    // Why: the whole contract. An archive hashing to what a trusted key signed for it passes.
    [TestMethod]
    public void AnArchiveMatchingItsSignedChecksum_Passes()
    {
        var sums = Sums((FileName, Archive), ("terraform_1.9.5_darwin_arm64.zip", [1, 2, 3]));

        HashiCorpReleases.Verify(Archive, FileName, sums, Sign(sums, Signer), TrustingTheSigner);
    }

    // Why: a checksum from the same host as the archive proves nothing about origin. Signed by anyone but the
    // release key, the sums file is refused before its contents are read — the refusal names the signer, not a
    // hash mismatch that would send somebody looking for a corrupted download.
    [TestMethod]
    public void AChecksumFileSignedByAnotherKey_IsRefused()
    {
        var sums = Sums((FileName, Archive));
        var someoneElse = NewKeyPair();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify(Archive, FileName, sums, Sign(sums, someoneElse), TrustingTheSigner));

        Assert.Contains("not signed", refusal.Message);
        Assert.Contains(someoneElse.KeyId.ToString("X16"), refusal.Message);
    }

    // Why: the same, against the real anchor. A sums file this suite signed is not one HashiCorp signed.
    [TestMethod]
    public void AChecksumFileNotSignedByHashiCorp_IsRefusedByTheEmbeddedKey()
    {
        var sums = Sums((FileName, Archive));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify(Archive, FileName, sums, Sign(sums, Signer), HashiCorpReleases.TrustedKeys));

        Assert.Contains(HashiCorpReleases.ReleaseKeyFingerprint, refusal.Message);
    }

    // Why: a signed checksum file and a different archive is the substitution the signature exists to catch.
    [TestMethod]
    public void AnArchiveThatDoesNotMatchItsSignedChecksum_IsRefused()
    {
        var sums = Sums((FileName, Archive));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify("something else"u8.ToArray(), FileName, sums, Sign(sums, Signer), TrustingTheSigner));

        Assert.Contains("does not match", refusal.Message);
    }

    // Why: a release that does not list this platform's archive at all has nothing to compare against, and
    // passing on "no line, so no mismatch" would be passing for the wrong reason.
    [TestMethod]
    public void AnArchiveTheChecksumFileDoesNotList_IsRefused()
    {
        var sums = Sums(("terraform_1.9.5_darwin_arm64.zip", Archive));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify(Archive, FileName, sums, Sign(sums, Signer), TrustingTheSigner));

        Assert.Contains("do not list", refusal.Message);
    }

    // Why: a line naming a longer file whose name ends in ours must not answer for ours.
    [TestMethod]
    public void AChecksumLine_MatchesTheFileNameWhole()
    {
        var sums = Sums(("old-" + FileName, Archive));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify(Archive, FileName, sums, Sign(sums, Signer), TrustingTheSigner));
    }

    // Why: an error page served where the signature should be is not a signature, and must read as "unsigned"
    // rather than as a parser fault.
    [TestMethod]
    public void BytesThatAreNotASignature_ReadAsUnsigned()
    {
        var sums = Sums((FileName, Archive));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => HashiCorpReleases.Verify(Archive, FileName, sums, "<html>404</html>"u8.ToArray(), TrustingTheSigner));

        Assert.Contains("not signed", refusal.Message);
    }

    /// <summary>A <c>SHA256SUMS</c> file in HashiCorp's layout: the hash, two spaces, the file name.</summary>
    private static byte[] Sums(params (string FileName, byte[] Content)[] entries) =>
        Encoding.UTF8.GetBytes(string.Concat(entries.Select(entry =>
            $"{Convert.ToHexStringLower(SHA256.HashData(entry.Content))}  {entry.FileName}\n")));

    /// <summary>A detached binary signature over <paramref name="content"/>, as <c>gpg --detach-sign</c> writes one.</summary>
    private static byte[] Sign(byte[] content, PgpKeyPair signer)
    {
        var generator = new PgpSignatureGenerator(PublicKeyAlgorithmTag.RsaGeneral, HashAlgorithmTag.Sha256);
        generator.InitSign(PgpSignature.BinaryDocument, signer.PrivateKey);
        generator.Update(content);

        return generator.Generate().GetEncoded();
    }

    private static PgpKeyPair NewKeyPair()
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(65537), new SecureRandom(), 2048, 25));

        return new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
    }
}
