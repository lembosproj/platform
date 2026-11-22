using System.Diagnostics;
using Lembos.Platform.Worker.Tests.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Fetching the tool binary a blueprint version pins, for every release the platform is tested with.
/// </summary>
/// <remarks>
/// <b>Against the real release hosts, because everything that can go wrong here is about them.</b> The
/// URL, the archive format and where the binary sits inside it are all facts about somebody else's
/// publishing layout, and a fixture would assert only that the test agreed with itself. What this catches
/// is the version pin meaning nothing — a run that fetches whatever it can reach, or fails at the first
/// exec with a message about an exec format.
/// <para>
/// Cached in a stable directory rather than a fresh one per run, because that is what the production path
/// does with it: the download is tens of megabytes and a second run should not repeat it.
/// </para>
/// <para>
/// Online only (<see cref="OnlineToolchainAttribute"/>): the toolchain workflow runs these, and
/// <see cref="PinnedReleasesTests"/> proves the same releases resolve without the network.
/// </para>
/// </remarks>
[TestClass]
[TestCategory("Toolchain")]
[OnlineToolchain]
public class ToolchainProvisionerTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly string DefaultHelm = new ToolchainConfig().HelmVersion;

    internal static ToolchainProvisioner Provisioner() =>
        new(
            new HttpClient(),
            new WorkspaceConfig
            {
                ToolchainDirectory = Path.Combine(Path.GetTempPath(), "lembos-toolchain-tests")
            },
            NullLogger<ToolchainProvisioner>.Instance);

    // Why: the terraform path is the one that verifies a signature, and the only way to know the embedded
    // key, the checksum layout and the archive name all agree with what HashiCorp actually publishes is to
    // fetch a real release through it. A fixture would assert only that the test agreed with itself.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.TerraformReleases), typeof(TestedToolchains))]
    public async Task EachTestedTerraform_IsFetchedVerified_AndItRuns(string version)
    {
        var executable = await Provisioner().TerraformAsync(version, TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(executable), $"No binary at {executable}.");

        Assert.Contains(version, await VersionAsync(executable), $"The binary at {executable} does not report {version}.");
    }

    // Why: the whole contract. A blueprint pins a version and the fleet has to run that one — a worker
    // running whatever its image carried would apply one blueprint with two different helm versions
    // depending on which machine picked it up.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.HelmReleases), typeof(TestedToolchains))]
    public async Task EachTestedHelm_IsWhatGetsFetched_AndItRuns(string version)
    {
        var executable = await Provisioner().HelmAsync(version, TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(executable), $"No binary at {executable}.");

        // Executed rather than merely present. An archive that unpacked to the wrong thing, or a binary
        // for the wrong architecture, both exist — and both fail here rather than in the middle of
        // somebody's rollout.
        var reported = await VersionAsync(executable);

        Assert.Contains(version, reported, $"The binary at {executable} reports '{reported.Trim()}' rather than {version}.");
    }

    // Why: the offline tests read recordings. A release republished under the same version — what a pin exists to
    // rule out — would leave them passing against checksums nobody serves any more.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.TerraformReleases), typeof(TestedToolchains))]
    public async Task WhatHashiCorpPublishesForEachTestedTerraform_IsWhatWasRecorded(string version)
    {
        var name = TestedToolchains.TerraformSums(version);

        var published = await new HttpClient().GetByteArrayAsync(
            HashiCorpReleases.ReleaseUrl("terraform", version, name), TestContext.CancellationToken);

        CollectionAssert.AreEqual(TestedToolchains.Recorded(name), published, $"{name} is not what was recorded.");
    }

    [TestMethod]
    [DynamicData(nameof(TestedToolchains.HelmReleases), typeof(TestedToolchains))]
    public async Task WhatHelmPublishesForEachTestedRelease_IsWhatWasRecorded(string version)
    {
        var recorded = System.Text.Encoding.UTF8.GetString(TestedToolchains.Recorded(TestedToolchains.HelmSums(version)));

        foreach (var (platform, architecture) in TestedToolchains.Platforms)
        {
            var archive = ToolchainProvisioner.HelmArchiveName(version, platform, architecture);

            var published = await new HttpClient().GetStringAsync(
                $"https://get.helm.sh/{archive}.sha256sum", TestContext.CancellationToken);

            Assert.Contains(published.Trim(), recorded, $"helm {version}'s published checksum for {archive} is not what was recorded.");
        }
    }

    // Why: a pin may or may not carry the `v` the release names use, and a blueprint author writing the
    // plain version should not get a 404 from a URL that is wrong by one character.
    [TestMethod]
    public async Task AVersionPinnedWithOrWithoutTheV_ReachesTheSameRelease()
    {
        var plain = await Provisioner().HelmAsync(DefaultHelm, TestContext.CancellationToken);
        var tagged = await Provisioner().HelmAsync($"v{DefaultHelm}", TestContext.CancellationToken);

        Assert.AreEqual(await VersionAsync(plain), await VersionAsync(tagged));
    }

    // Why: the second fetch is the ordinary case — a fleet runs many rollouts and downloads once. It also
    // exercises the path that finds an already-unpacked binary, which is where a layout assumption would
    // show up as a re-download every time.
    [TestMethod]
    public async Task ASecondFetchOfTheSameVersion_ComesFromTheCache()
    {
        var first = await Provisioner().HelmAsync(DefaultHelm, TestContext.CancellationToken);

        var started = Stopwatch.GetTimestamp();
        var second = await Provisioner().HelmAsync(DefaultHelm, TestContext.CancellationToken);
        var elapsed = Stopwatch.GetElapsedTime(started);

        Assert.AreEqual(first, second);
        Assert.IsLessThan(
            TimeSpan.FromSeconds(2), elapsed,
            "The second fetch took long enough to have downloaded again.");
    }

    // Why: a version that was never released has to fail as a fetch rather than leaving an empty
    // directory behind that the next caller reads as a cached toolchain.
    [TestMethod]
    public async Task AVersionThatWasNeverReleased_Fails()
    {
        var refusal = await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => Provisioner().HelmAsync("0.0.0-nope", TestContext.CancellationToken));

        // The status rather than the exception type: an unreachable host throws the same type with no
        // status, and passing on that would be passing for the wrong reason.
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, refusal.StatusCode);

        var root = Path.Combine(
            Path.GetTempPath(), "lembos-toolchain-tests", "helm", "0.0.0-nope");

        Assert.IsEmpty(
            System.IO.Directory.EnumerateFiles(root, "helm*", SearchOption.AllDirectories),
            "A failed fetch left something behind that the next caller would read as cached.");
    }

    /// <summary>What the binary says it is. Both tools print their version first on <c>version</c>; helm's <c>--short</c> is ignored by terraform's.</summary>
    internal static async Task<string> VersionAsync(string executable)
    {
        using var process = Process.Start(new ProcessStartInfo(executable, "version")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        var output = await process.StandardOutput.ReadToEndAsync();

        await process.WaitForExitAsync();

        return output;
    }
}
