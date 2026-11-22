using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace Lembos.Platform.Worker.Tools.Execution.Toolchain;

/// <summary>
/// A release whose publisher signs its checksum file with an OpenPGP key. The archive is refused unless the checksum
/// file carries a signature by a key that this assembly trusts, and names the archive's hash. HashiCorp's and
/// OpenTofu's releases are checked this way.
/// </summary>
/// <remarks>
/// A checksum beside the archive on the same host proves that the download arrived intact. It proves nothing about
/// where the download came from: whoever can serve a different archive can serve a different checksum. The signature
/// over the checksum file is what proves origin. The key it is checked against travels with this assembly rather than
/// being fetched. A fetched key would prove whatever the same host wanted it to prove.
/// </remarks>
internal static class SignedReleases
{
    /// <summary>
    /// Refuses <paramref name="archive"/> unless <paramref name="sums"/> is signed by a key in
    /// <paramref name="trusted"/> and names the archive's hash under <paramref name="fileName"/>.
    /// </summary>
    /// <remarks>
    /// The signature is checked first, then the hash. The order matters for what a failure says. A checksum file that
    /// no trusted key signed is not worth reading. Reporting a hash mismatch against it would send somebody looking
    /// for a corrupted download when the problem is who produced the file.
    /// </remarks>
    internal static void Verify(
        ReadOnlySpan<byte> archive,
        string fileName,
        byte[] sums,
        byte[] signature,
        PgpPublicKeyRingBundle trusted,
        string publisher,
        string fingerprint)
    {
        var expected = SignedChecksum(fileName, sums, signature, trusted, publisher, fingerprint);

        var actual = Convert.ToHexStringLower(SHA256.HashData(archive));

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{fileName} hashes to {actual}, but {publisher} signed {expected} for it. "
                + "The download does not match what was released.");
        }
    }

    /// <summary>
    /// The hash <paramref name="sums"/> lists for <paramref name="fileName"/>, once the file is shown to be signed by
    /// a key in <paramref name="trusted"/>. Otherwise the file is refused.
    /// </summary>
    internal static string SignedChecksum(
        string fileName, byte[] sums, byte[] signature, PgpPublicKeyRingBundle trusted, string publisher, string fingerprint)
    {
        if (!IsSignedByTrustedKey(sums, signature, trusted, out var signedBy))
        {
            throw new InvalidOperationException(
                $"The checksums for {fileName} are not signed by {publisher}'s release key "
                + $"(fingerprint {fingerprint}){signedBy}. The download is not what {publisher} released.");
        }

        return ChecksumFor(fileName, Encoding.UTF8.GetString(sums))
            ?? throw new InvalidOperationException(
                $"{publisher}'s signed checksums for this release do not list {fileName}.");
    }

    /// <summary>
    /// Whether any signature in <paramref name="signature"/> is a valid signature over <paramref name="signed"/>
    /// by a key in <paramref name="trusted"/>.
    /// </summary>
    /// <param name="signedBy">
    /// For the refusal: which key ids the file was signed with, when none of them is trusted. Empty when the
    /// bytes were not a signature at all.
    /// </param>
    private static bool IsSignedByTrustedKey(
        byte[] signed,
        byte[] signature,
        PgpPublicKeyRingBundle trusted,
        out string signedBy)
    {
        signedBy = string.Empty;

        PgpSignatureList? signatures;

        try
        {
            using var stream = PgpUtilities.GetDecoderStream(new MemoryStream(signature, writable: false));
            signatures = new PgpObjectFactory(stream).NextPgpObject() as PgpSignatureList;
        }
        catch (IOException)
        {
            // Not OpenPGP at all — an error page served where the signature should be. Reported as unsigned,
            // which is what it is.
            return false;
        }

        if (signatures is null || signatures.Count == 0)
            return false;

        var untrusted = new List<string>();

        for (var index = 0; index < signatures.Count; index++)
        {
            var candidate = signatures[index];
            var key = trusted.GetPublicKey(candidate.KeyId);

            if (key is null)
            {
                untrusted.Add(candidate.KeyId.ToString("X16"));
                continue;
            }

            candidate.InitVerify(key);
            candidate.Update(signed);

            if (candidate.Verify())
                return true;
        }

        if (untrusted.Count > 0)
            signedBy = $"; signed by {string.Join(", ", untrusted)}";

        return false;
    }

    /// <summary>
    /// The hash that a <c>SHA256SUMS</c> file lists for <paramref name="fileName"/>, or null when it lists none.
    /// </summary>
    /// <remarks>
    /// Each line is <c>&lt;hash&gt;  &lt;filename&gt;</c>. The file name is matched whole, so a line for another file
    /// whose name starts with this one cannot be taken for it.
    /// </remarks>
    private static string? ChecksumFor(string fileName, string sums)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 2 && string.Equals(parts[1], fileName, StringComparison.Ordinal))
                return parts[0];
        }

        return null;
    }

    /// <summary>The keys embedded under <paramref name="resource"/>.</summary>
    internal static PgpPublicKeyRingBundle LoadKeys(string resource)
    {
        using var stream = typeof(SignedReleases).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The embedded release key '{resource}' is missing from this build.");

        using var decoded = PgpUtilities.GetDecoderStream(stream);

        return new PgpPublicKeyRingBundle(decoded);
    }
}
