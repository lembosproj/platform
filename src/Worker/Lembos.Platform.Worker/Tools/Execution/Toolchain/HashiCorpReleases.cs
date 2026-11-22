using Org.BouncyCastle.Bcpg.OpenPgp;

namespace Lembos.Platform.Worker.Tools.Execution.Toolchain;

/// <summary>
/// Fetches a HashiCorp release archive, and refuses it unless the release's checksum file carries HashiCorp's
/// signature and names the archive's hash.
/// </summary>
/// <remarks>
/// A checksum beside the archive on the same host proves that the download arrived intact. It proves nothing about
/// where the download came from: whoever can serve a different archive can serve a different checksum. The signature
/// over the checksum file is what proves origin. The key it is checked against travels with this assembly rather than
/// being fetched. A fetched key would prove whatever the same host wanted it to prove. It is HashiCorp's published
/// release-signing key, and <c>HashiCorpReleasesTests</c> pins the embedded copy by fingerprint so that nobody can
/// swap it without notice.
/// <para>
/// A binary fetched here runs against somebody's cloud account. That is why a mismatch is refused rather than only
/// warned about. <c>ArtifactFetcher</c> makes the same judgement when a pinned digest does not match what a reference
/// resolved to.
/// </para>
/// </remarks>
internal static class HashiCorpReleases
{
    /// <summary>
    /// The fingerprint that HashiCorp publishes for its release-signing key. The embedded copy must match it.
    /// </summary>
    public const string ReleaseKeyFingerprint = "C874011F0AB405110D02105534365D9472D7468F";

    private const string KeyResource = "Lembos.Platform.Worker.hashicorp-release-key.asc";

    private static readonly Lazy<PgpPublicKeyRingBundle> Trusted = new(LoadTrustedKeys);

    /// <summary>The key material every release is checked against.</summary>
    public static PgpPublicKeyRingBundle TrustedKeys => Trusted.Value;

    /// <summary>
    /// The URL of a release file, in HashiCorp's release layout. The layout is stable and has no version of its own.
    /// </summary>
    public static string ReleaseUrl(string product, string version, string fileName) =>
        $"https://releases.hashicorp.com/{product}/{version}/{fileName}";

    /// <summary>The archive named by <paramref name="fileName"/>, once it has passed the two checks.</summary>
    public static async Task<byte[]> FetchVerifiedAsync(
        HttpClient client,
        string product,
        string version,
        string fileName,
        CancellationToken ct)
    {
        var archive = await client.GetByteArrayAsync(ReleaseUrl(product, version, fileName), ct);

        var sumsUrl = ReleaseUrl(product, version, $"{product}_{version}_SHA256SUMS");
        var sums = await client.GetByteArrayAsync(sumsUrl, ct);
        var signature = await client.GetByteArrayAsync($"{sumsUrl}.sig", ct);

        Verify(archive, fileName, sums, signature, TrustedKeys);

        return archive;
    }

    /// <summary>
    /// Refuses <paramref name="archive"/> unless <paramref name="sums"/> is signed by a key in
    /// <paramref name="trusted"/> and names the archive's hash under <paramref name="fileName"/>
    /// (<see cref="SignedReleases"/>).
    /// </summary>
    internal static void Verify(
        ReadOnlySpan<byte> archive,
        string fileName,
        byte[] sums,
        byte[] signature,
        PgpPublicKeyRingBundle trusted) =>
        SignedReleases.Verify(archive, fileName, sums, signature, trusted, Publisher, ReleaseKeyFingerprint);

    /// <summary>The hash HashiCorp's signed <paramref name="sums"/> lists for <paramref name="fileName"/>.</summary>
    internal static string SignedChecksum(string fileName, byte[] sums, byte[] signature, PgpPublicKeyRingBundle trusted) =>
        SignedReleases.SignedChecksum(fileName, sums, signature, trusted, Publisher, ReleaseKeyFingerprint);

    private const string Publisher = "HashiCorp";

    private static PgpPublicKeyRingBundle LoadTrustedKeys() => SignedReleases.LoadKeys(KeyResource);
}
