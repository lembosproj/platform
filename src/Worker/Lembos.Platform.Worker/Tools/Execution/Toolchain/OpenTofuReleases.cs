using Org.BouncyCastle.Bcpg.OpenPgp;

namespace Lembos.Platform.Worker.Tools.Execution.Toolchain;

/// <summary>
/// Fetches an OpenTofu release archive from its GitHub release, and refuses it unless the release's checksum file
/// carries OpenTofu's signature and names the archive's hash (<see cref="SignedReleases"/>).
/// </summary>
/// <remarks>
/// OpenTofu signs each release's <c>tofu_{version}_SHA256SUMS</c> twice: with its OpenPGP release key, in
/// <c>.gpgsig</c>, and keyless with cosign, in <c>.sig</c> and <c>.pem</c>. The OpenPGP signature is the one checked,
/// as HashiCorp's is. It is checked against OpenTofu's published key, embedded here, which is the key that OpenTofu's
/// own installer pins. <c>OpenTofuReleasesTests</c> pins the copy by fingerprint so that nobody can swap it without
/// notice. Checking the cosign signature would need a Sigstore client and the transparency log, and would give no
/// stronger answer.
/// </remarks>
internal static class OpenTofuReleases
{
    /// <summary>
    /// The fingerprint that OpenTofu publishes for its release-signing key. The embedded copy must match it.
    /// </summary>
    public const string ReleaseKeyFingerprint = "E3E6E43D84CB852EADB0051D0C0AF313E5FD9F80";

    private const string KeyResource = "Lembos.Platform.Worker.opentofu-release-key.asc";

    private const string Publisher = "OpenTofu";

    private static readonly Lazy<PgpPublicKeyRingBundle> Trusted = new(() => SignedReleases.LoadKeys(KeyResource));

    /// <summary>The key material every release is checked against.</summary>
    public static PgpPublicKeyRingBundle TrustedKeys => Trusted.Value;

    /// <summary>A file of a release, as GitHub serves it under the release's tag.</summary>
    public static string ReleaseUrl(string version, string fileName) =>
        $"https://github.com/opentofu/opentofu/releases/download/v{version.TrimStart('v')}/{fileName}";

    /// <summary>The checksum file OpenTofu publishes for <paramref name="version"/>.</summary>
    public static string SumsName(string version) => $"tofu_{version.TrimStart('v')}_SHA256SUMS";

    /// <summary>The archive named by <paramref name="fileName"/>, once it has passed the two checks.</summary>
    public static async Task<byte[]> FetchVerifiedAsync(
        HttpClient client,
        string version,
        string fileName,
        CancellationToken ct)
    {
        var archive = await client.GetByteArrayAsync(ReleaseUrl(version, fileName), ct);

        var sumsUrl = ReleaseUrl(version, SumsName(version));
        var sums = await client.GetByteArrayAsync(sumsUrl, ct);
        var signature = await client.GetByteArrayAsync($"{sumsUrl}.gpgsig", ct);

        Verify(archive, fileName, sums, signature, TrustedKeys);

        return archive;
    }

    /// <inheritdoc cref="SignedReleases.Verify"/>
    internal static void Verify(
        ReadOnlySpan<byte> archive,
        string fileName,
        byte[] sums,
        byte[] signature,
        PgpPublicKeyRingBundle trusted) =>
        SignedReleases.Verify(archive, fileName, sums, signature, trusted, Publisher, ReleaseKeyFingerprint);

    /// <summary>The hash OpenTofu's signed <paramref name="sums"/> lists for <paramref name="fileName"/>.</summary>
    internal static string SignedChecksum(string fileName, byte[] sums, byte[] signature, PgpPublicKeyRingBundle trusted) =>
        SignedReleases.SignedChecksum(fileName, sums, signature, trusted, Publisher, ReleaseKeyFingerprint);
}
