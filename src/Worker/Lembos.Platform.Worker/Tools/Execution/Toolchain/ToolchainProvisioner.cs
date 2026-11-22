using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Lembos.Platform.Worker.Tools.Execution.Configuration;

namespace Lembos.Platform.Worker.Tools.Execution.Toolchain;

/// <summary>
/// Fetches and caches the tool binary a blueprint version pins.
/// </summary>
/// <remarks>
/// <c>BlueprintTool.Version</c> states the contract that this implements: the executor fetches the binary from its
/// official distribution, using the pinned version. That is what makes a pin mean something. A fleet that ran
/// whatever its image carried would apply one blueprint with two different Terraform versions, depending on which
/// worker picked it up. And Terraform state records the version that wrote it.
/// <para>
/// Cached rather than downloaded per step: the download is tens of megabytes, and the rest of a step is seconds of
/// work. The cache is in <c>Tools:Workspace:ToolchainDirectory</c>, so a deployment can put it on a volume and keep
/// it across restarts.
/// </para>
/// <para>
/// <b>Nothing runs that was not verified.</b> A binary fetched here runs applies against somebody's cloud account
/// with the execution agent's credentials. So the download is checked against what its project released before it
/// is unpacked: Terraform against HashiCorp's signed checksums
/// (<see cref="HashiCorpReleases"/>), OpenTofu against its own (<see cref="OpenTofuReleases"/>), Helm against the
/// checksum published beside the archive.
/// </para>
/// </remarks>
internal sealed class ToolchainProvisioner(
    HttpClient client,
    WorkspaceConfig workspace,
    ILogger<ToolchainProvisioner> logger)
{
    internal const string HttpClientName = "toolchain-releases";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Removes tool versions that no step has taken for <paramref name="olderThan"/>, and returns the number removed.
    /// </summary>
    /// <remarks>
    /// Use is the write time of the version directory, which is set whenever a step takes the binary. A step holds a
    /// tool for at most its activity's hour. So a version untouched for the retention period belongs to no step in
    /// flight. The gate keeps a download from landing in a directory that is being deleted.
    /// </remarks>
    public async Task<int> EvictUnusedAsync(TimeSpan olderThan, CancellationToken ct, DateTime? now = null)
    {
        var cutoff = (now ?? DateTime.UtcNow) - olderThan;
        var removed = 0;

        await Gate.WaitAsync(ct);

        try
        {
            foreach (var tool in new[] { "terraform", "tofu", "helm" })
            {
                var versions = Path.Combine(workspace.ToolchainDirectory, tool);

                if (!System.IO.Directory.Exists(versions))
                    continue;

                foreach (var version in System.IO.Directory.EnumerateDirectories(versions))
                {
                    if (System.IO.Directory.GetLastWriteTimeUtc(version) >= cutoff)
                        continue;

                    logger.LogInformation(
                        "Evicting {Tool} {Version}, unused since {LastUse:u}.",
                        tool, Path.GetFileName(version), System.IO.Directory.GetLastWriteTimeUtc(version));
                    System.IO.Directory.Delete(version, recursive: true);
                    removed++;
                }
            }
        }
        finally
        {
            Gate.Release();
        }

        return removed;
    }

    /// <summary>Records that a step took this version now, which is what the sweeper reads.</summary>
    private static void Touch(string root)
    {
        try
        {
            System.IO.Directory.SetLastWriteTimeUtc(root, DateTime.UtcNow);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A version that cannot be marked ages out and is fetched again; not worth failing a step over.
        }
    }

    /// <summary>Where the pinned terraform binary is, fetching it if this worker has not seen it before.</summary>
    public Task<string> TerraformAsync(string version, CancellationToken ct = default) =>
        ZippedAsync(
            "terraform", version, TerraformArchiveName(version, Platform(), Architecture()),
            fileName => HashiCorpReleases.ReleaseUrl("terraform", version, fileName),
            fileName => HashiCorpReleases.FetchVerifiedAsync(client, "terraform", version, fileName, ct),
            ct);

    /// <summary>Where the pinned tofu binary is, fetching it if this worker has not seen it before.</summary>
    public Task<string> OpenTofuAsync(string version, CancellationToken ct = default) =>
        ZippedAsync(
            "tofu", version, OpenTofuArchiveName(version, Platform(), Architecture()),
            fileName => OpenTofuReleases.ReleaseUrl(version, fileName),
            fileName => OpenTofuReleases.FetchVerifiedAsync(client, version, fileName, ct),
            ct);

    /// <summary>
    /// Where a module tool's pinned binary is, fetching it through <paramref name="fetchVerified"/> if this worker has
    /// not seen it before. The release is a zip that holds one executable named for the tool.
    /// </summary>
    private async Task<string> ZippedAsync(
        string tool,
        string version,
        string fileName,
        Func<string, string> urlOf,
        Func<string, Task<byte[]>> fetchVerified,
        CancellationToken ct)
    {
        var root = Path.Combine(workspace.ToolchainDirectory, tool, version);

        var executable = Path.Combine(root, OperatingSystem.IsWindows() ? $"{tool}.exe" : tool);

        if (File.Exists(executable))
        {
            Touch(root);
            return executable;
        }

        // One download at a time, and one worker process per toolchain directory — which is what makes an
        // in-process gate the whole answer rather than half of one. Two steps starting together would
        // otherwise both fetch and both unzip into the same directory, and the loser would be reading a
        // half-written binary: an exec-format error, or a plugin that never answers its handshake.
        //
        // The directory is not shared across processes. A worker instance is a container with its own
        // filesystem, and the app host runs a single replica for exactly this reason — see
        // WorkspaceConfig, which states the topology these paths assume.
        await Gate.WaitAsync(ct);

        try
        {
            if (File.Exists(executable))
                return executable;

            System.IO.Directory.CreateDirectory(root);

            logger.LogInformation("Fetching {Tool} {Version} from {Url}", tool, version, urlOf(fileName));

            // Verified before it is unpacked: the publisher signs the release's checksum file, and the archive has
            // to hash to what that file says. Unpacking first and checking after would leave a binary on disk
            // that the next caller reads as cached.
            var archive = await fetchVerified(fileName);

            using (var buffered = new MemoryStream(archive, writable: false))
            await using (var zip = new ZipArchive(buffered, ZipArchiveMode.Read))
            {
                await zip.ExtractToDirectoryAsync(root, overwriteFiles: true, cancellationToken: ct);
            }

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);

            return executable;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Where the pinned helm binary is, fetching it if this worker has not seen it before.
    /// </summary>
    /// <remarks>
    /// The same contract as <see cref="TerraformAsync"/>: a blueprint version pins a version, and the executor
    /// fetches exactly that. There are two differences that matter.
    /// <para>
    /// <b>No plugin cache, and so no locking.</b> Terraform links a provider of several hundred megabytes from a
    /// shared directory into every workspace that uses it. That is why that path carries a cross-process lock and a
    /// great deal of care about who may delete what. A chart is a tarball of templates. Every step fetches its own,
    /// and there is nothing shared to corrupt.
    /// </para>
    /// <para>
    /// <b>The download is verified.</b> Helm publishes a checksum beside every archive, and its own documentation
    /// asks callers to check it, because the release assets travel through a CDN. A binary that arrives wrong is a
    /// binary that this fleet is about to run against somebody's production cluster. So a mismatch is refused.
    /// <c>ArtifactFetcher</c> makes the same judgement when a pinned digest does not match what a reference resolved
    /// to.
    /// </para>
    /// </remarks>
    public async Task<string> HelmAsync(string version, CancellationToken ct = default)
    {
        var root = Path.Combine(workspace.ToolchainDirectory, "helm", version);
        var name = OperatingSystem.IsWindows() ? "helm.exe" : "helm";

        if (Executable(root, name) is { } cached)
        {
            Touch(root);
            return cached;
        }

        // One download at a time, for the reason the terraform path takes the same gate: two steps starting
        // together would both fetch and both unpack into the same directory, and the loser would be
        // reading a half-written binary — an exec-format error, or a process that never answers.
        await Gate.WaitAsync(ct);

        try
        {
            if (Executable(root, name) is { } raced)
                return raced;

            System.IO.Directory.CreateDirectory(root);

            var url = $"https://get.helm.sh/{HelmArchiveName(version, Platform(), Architecture())}";
            logger.LogInformation("Fetching helm {Version} from {Url}", version, url);

            var archive = await client.GetByteArrayAsync(url, ct);

            await VerifyAsync(archive, $"{url}.sha256sum", url, ct);

            await UnpackAsync(archive, root, ct);

            var executable = Executable(root, name)
                ?? throw new InvalidOperationException(
                    $"The helm {version} archive contained no '{name}'.");

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }

            return executable;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// The binary inside an unpacked toolchain directory, wherever the archive put it.
    /// </summary>
    /// <remarks>
    /// Searched rather than assumed. Helm's archive nests the binary under a platform directory, such as
    /// <c>darwin-arm64/helm</c>, as its install documentation states. Hard-coding that path would make a layout
    /// change fail as "no such file", against a path that nobody would think to question. A toolchain directory holds
    /// one unpacked release and nothing else, so the search is over a handful of entries.
    /// </remarks>
    private static string? Executable(string root, string name) =>
        System.IO.Directory.Exists(root)
            ? System.IO.Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault()
            : null;

    /// <summary>
    /// Refuses an archive that is not the one the checksum names.
    /// </summary>
    /// <remarks>
    /// A checksum file is <c>&lt;hash&gt;  &lt;filename&gt;</c>, so only the first token is read.
    /// <para>
    /// Integrity and not origin. The checksum comes from the host that served the archive, so it catches a corrupted
    /// download but not a substituted one. Helm's releases are signed by whichever maintainer made the release,
    /// against a key list that changes with the maintainers. That is why the signature is not checked here, as
    /// HashiCorp's is for terraform (<see cref="HashiCorpReleases"/>). A blueprint that pinned the archive digest
    /// beside the version would close that gap. Nothing pins one yet.
    /// </para>
    /// </remarks>
    private async Task VerifyAsync(byte[] archive, string checksumUrl, string url, CancellationToken ct)
    {
        var published = await client.GetStringAsync(checksumUrl, ct);

        var expected = published.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        if (string.IsNullOrWhiteSpace(expected))
            throw new InvalidOperationException($"No checksum was published at {checksumUrl}.");

        var actual = Convert.ToHexStringLower(SHA256.HashData(archive));

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{url} hashes to {actual}, but its published checksum is {expected}. "
                + "The download does not match what was released.");
        }
    }

    /// <summary>Unpacks whichever archive this platform's release is published as.</summary>
    /// <remarks>
    /// Helm ships a zip for Windows and a gzipped tar everywhere else, which is why this is not simply the
    /// <see cref="ZipArchive"/> the terraform path uses.
    /// </remarks>
    private static async Task UnpackAsync(byte[] archive, string root, CancellationToken ct)
    {
        using var buffered = new MemoryStream(archive, writable: false);

        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(buffered, ZipArchiveMode.Read);
            zip.ExtractToDirectory(root, overwriteFiles: true);
            return;
        }

        await using var decompressed = new GZipStream(buffered, CompressionMode.Decompress);

        await TarFile.ExtractToDirectoryAsync(decompressed, root, overwriteFiles: true, ct);
    }

    /// <summary>
    /// The archive that a Helm release publishes for one platform, in Helm's release layout. Helm's install
    /// documentation states the layout, and it is stable across versions. The checksum file lists the archive under
    /// this name.
    /// </summary>
    /// <remarks>
    /// <c>get.helm.sh</c> is the CDN that the project publishes release assets through. The archive is named for the
    /// platform, and the binary sits inside a directory of the same name. The method takes any platform, not only
    /// this process's, so that the recorded checksums can be checked for every platform the Worker runs on.
    /// </remarks>
    internal static string HelmArchiveName(string version, string platform, string architecture)
    {
        // A pin may or may not carry the `v` the release names use. Accepting both means a blueprint that
        // writes `3.16.2` and one that writes `v3.16.2` reach the same release rather than one of them
        // failing on a URL that is wrong by one character.
        var tag = version.StartsWith('v') ? version : $"v{version}";

        var extension = platform == "windows" ? "zip" : "tar.gz";

        return $"helm-{tag}-{platform}-{architecture}.{extension}";
    }

    /// <summary>
    /// The archive that a Terraform release names for one platform. Its checksum file lists it under the same name.
    /// </summary>
    internal static string TerraformArchiveName(string version, string platform, string architecture) =>
        $"terraform_{version}_{platform}_{architecture}.zip";

    internal static string OpenTofuArchiveName(string version, string platform, string architecture) =>
        $"tofu_{version.TrimStart('v')}_{platform}_{architecture}.zip";

    /// <summary>The operating system, as every project spells it in a release name.</summary>
    private static string Platform() =>
        OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "darwin"
        : "linux";

    /// <summary>
    /// The architecture of the process doing the fetching.
    /// </summary>
    /// <remarks>
    /// Read from the running process rather than assumed. A worker on arm64 that is handed an amd64 binary fails with
    /// an exec-format error that says nothing about why.
    /// </remarks>
    private static string Architecture() =>
        RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "amd64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            var other => throw new NotSupportedException($"No build for {other}.")
        };

}
