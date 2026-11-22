using System.Diagnostics;
using System.Net.Sockets;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using LibGit2Sharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Fetching a blueprint's module or chart from the reference its version pinned.
/// </summary>
/// <remarks>
/// Two halves, because the two questions want different fixtures. How a git reference resolves is checked against a
/// repository the test builds, tagged both ways a tag is cut. Whether the sample's pins are true is checked against
/// the registry the sample's blueprints name, because that is exactly the thing a fixture would have to invent.
/// <para>
/// The registry half is skipped rather than failed when the network is unavailable. A developer without it should
/// not be told their change broke the fetcher.
/// </para>
/// </remarks>
[TestClass]
public class ArtifactFetcherTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Charts = "oci://ghcr.io/lembosproj/northwind/charts";

    private const string Modules = "oci://ghcr.io/lembosproj/northwind/modules";

    private string _directory = null!;

    private string _origin = null!;

    private static ArtifactFetcher Fetcher(IHttpClientFactory clients) =>
        new(NullLogger<ArtifactFetcher>.Instance,
            new OciArtifactFetcher(clients, NullLogger<OciArtifactFetcher>.Instance));

    /// <summary>A fetcher for git; its registry half is never reached by a git coordinate.</summary>
    private sealed class NoRegistry : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("A git fetch reached a registry.");
    }

    private sealed class Network : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    [TestInitialize]
    public void Setup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lembos-artifact-{Guid.CreateVersion7():N}");
        _directory = Path.Combine(root, "fetched");
        _origin = Path.Combine(root, "origin");
    }

    [TestCleanup]
    public void Cleanup()
    {
        var root = Path.GetDirectoryName(_directory)!;

        if (System.IO.Directory.Exists(root))
            System.IO.Directory.Delete(root, recursive: true);
    }

    // ── Git ──

    // Why: an annotated tag's target is the annotation object, not the commit it wraps — so a tag lookup that
    // yields the target hands back an object id no pinned digest is ever compared against. Whether a tag resolved
    // to its commit then depended on how it was cut, and only one of those two answers is the commit.
    [TestMethod]
    [DataRow("eks/v1.0.0", false)]
    [DataRow("eks/v1.1.0", true)]
    public async Task ATagResolvesToItsCommitHoweverItWasCut(string reference, bool annotated)
    {
        // Given
        var origin = Origin();
        var commit = annotated ? origin.Annotated : origin.Lightweight;
        var coordinate = new ArtifactCoordinate("Git", _origin, null, reference, commit, "eks");

        // When
        var fetched = await Fetcher(new NoRegistry()).FetchAsync(coordinate, _directory, ct: TestContext.CancellationToken);

        // Then
        Assert.AreEqual(commit, fetched.ResolvedDigest);

        // And the module is actually there, which is the other half of a fetch: a reference that resolves
        // to a commit without the directory is a version pinned to a path that has moved.
        Assert.IsTrue(File.Exists(Path.Combine(fetched.ModuleDirectory, "main.tf")), $"'eks' has no main.tf at {reference}.");
    }

    // Why: the pin is a supply-chain control, and a control that cannot fire is not one. A tag moved under
    // a version meant to be immutable has to stop the run rather than provision whatever is there now.
    [TestMethod]
    public async Task AGitReferenceThatMovedUnderItsPinIsRefused()
    {
        // Given — the right tag, pinned to the commit a different tag names.
        var origin = Origin();
        var coordinate = new ArtifactCoordinate("Git", _origin, null, "eks/v1.0.0", origin.Annotated, "eks");

        // When
        var refusal = await RefusedAsync(Fetcher(new NoRegistry()), coordinate);

        // Then
        Assert.AreEqual(ArtifactFetchFailure.DigestMismatch, refusal.Failure);
    }

    [TestMethod]
    public async Task AGitTagThatWasNeverCut_IsNotFound()
    {
        // Given
        Origin();
        var coordinate = new ArtifactCoordinate("Git", _origin, null, "eks/v9.9.9", null, "eks");

        // When
        var refusal = await RefusedAsync(Fetcher(new NoRegistry()), coordinate);

        // Then
        Assert.AreEqual(ArtifactFetchFailure.ReferenceNotFound, refusal.Failure);
    }

    /// <summary>
    /// A repository holding one module at two commits: the first tagged lightweight, the second annotated.
    /// </summary>
    private (string Lightweight, string Annotated) Origin()
    {
        Repository.Init(_origin);

        using var repository = new Repository(_origin);
        var author = new Signature("Lembos", "lembos@example.test", DateTimeOffset.UtcNow);

        string Commit(string content)
        {
            var module = Path.Combine(_origin, "eks");
            System.IO.Directory.CreateDirectory(module);
            File.WriteAllText(Path.Combine(module, "main.tf"), content);
            Commands.Stage(repository, "*");

            return repository.Commit(content, author, author).Sha;
        }

        var lightweight = Commit("# 1.0.0");
        repository.ApplyTag("eks/v1.0.0");

        var annotated = Commit("# 1.1.0");
        repository.ApplyTag("eks/v1.1.0", author, "eks 1.1.0");

        return (lightweight, annotated);
    }

    // ── The sample's registry ──

    // Why: these are the digests the Orchestrator's seed pins (Northwind), written out rather than read from it —
    // the worker may not reference the Orchestrator's seeding. A pin nothing checks is only checked by the first
    // deployment that refuses it, so every one is restated here against the package it names.
    [TestMethod]
    [DataRow(Charts, "web-service", "2.9.0", "sha256:e15a11867df940d997dd0dfc56b10a0c2e8fa306add5295ae25ff6db310c854c", "Chart.yaml")]
    [DataRow(Charts, "worker", "1.11.0", "sha256:0b981d0b06a5a957bf390a7a58b293a7636b98290d9353f533ce3db00399e217", "Chart.yaml")]
    // The deprecated versions the sample says still resolve, and the staged one it checks before publishing.
    [DataRow(Charts, "web-service", "2.6.0", "sha256:b4bb5e6aba2cd65122b32b490eca20c5f190a57d7f3176fb256c80c5022d4eeb", "Chart.yaml")]
    [DataRow(Charts, "web-service", "2.4.0", "sha256:50e7fd1a7617202f029c544e2023cbba242497df0f03cba9c98d3aa2523e4e30", "Chart.yaml")]
    [DataRow(Charts, "web-service", "2.2.0", "sha256:9356ba44441127d0507ec2b164746afa250d5fe519fe56f5054fe709c2a13337", "Chart.yaml")]
    [DataRow(Charts, "web-service", "2.5.0-rc.1", "sha256:b8ae14ec02d80db389d40ab5702853d5887210b91a43c11a9fbe26745c7ebdb3", "Chart.yaml")]
    [DataRow(Charts, "worker", "1.10.0", "sha256:d1104e8a8bbcc9dfe371b1350de68ba4bbd30762df6adc362205c6e126b600c1", "Chart.yaml")]
    [DataRow(Charts, "worker", "1.9.0", "sha256:e63b0fcc4cada4c9b3e7b1b64acd23b65055278f683c43d6b5b70b70f17f156b", "Chart.yaml")]
    [DataRow(Modules, "postgres-cluster", "3.5.0", "sha256:4f3b2ced26f76cb2fcbd7e47278349b0af61cc391aa8bd5f1a3a0d2086b06312", "main.tf")]
    [DataRow(Modules, "redis-cache", "2.1.0", "sha256:abb9533df625394e634a8bb8f4e3109d32004385c023e439ff30007ff1d7b5b3", "main.tf")]
    [DataRow(Modules, "aws-landing-zone", "3.1.0", "sha256:581fb0f3ca66faaa819f32dbb48adc814fd942a00300ceb69a84a7f7d1219a27", "main.tf")]
    [DataRow(Modules, "kubernetes-namespace", "1.4.0", "sha256:ca6698767056831f0ffa10c799368a511841456a470f7e9c5b3e03a27ba9fbb7", "main.tf")]
    public async Task TheSamplesPinnedVersions_ResolveToTheirDigests(
        string registry, string package, string version, string digest, string entryFile)
    {
        // Given
        var coordinate = new ArtifactCoordinate("Oci", registry, package, version, digest, null);

        // When
        var fetched = await FromTheRegistryAsync(coordinate);

        // Then
        Assert.AreEqual(digest, fetched.ResolvedDigest);

        // And what came back is the module or chart, which is the half a resolved reference does not prove. `helm upgrade`
        // against a directory with no Chart.yaml fails on the chart rather than on the release, which sends a
        // reader looking in the wrong place; a module with no main.tf plans nothing and says so politely.
        Assert.IsTrue(
            File.Exists(Path.Combine(fetched.ModuleDirectory, entryFile)),
            $"{package}:{version} unpacked without its {entryFile}.");
    }

    // Why: the sample carries one withdrawn version that was never pushed — web-service 2.3.0, pulled because it
    // shipped a readiness probe pointed at the liveness path. A run pinned to it has to fail on the fetch, and
    // saying so here is what keeps that row honest: if somebody pushes the version, the catalogue's claim that it
    // is gone becomes false and nothing else would notice.
    [TestMethod]
    public async Task TheWithdrawnVersionThatWasPulled_CannotBeFetched()
    {
        // Given
        var coordinate = new ArtifactCoordinate("Oci", Charts, "web-service", "2.3.0", null, null);

        // When
        var refusal = await FromTheRegistryRefusedAsync(coordinate);

        // Then
        Assert.AreEqual(ArtifactFetchFailure.ReferenceNotFound, refusal.Failure);
    }

    // ── Fetching ──

    private async Task<FetchedArtifact> FromTheRegistryAsync(ArtifactCoordinate coordinate)
    {
        try
        {
            return await Fetcher(new Network()).FetchAsync(coordinate, _directory, ct: TestContext.CancellationToken);
        }
        catch (Exception failure) when (IsUnreachable(failure))
        {
            Assert.Inconclusive(
                "ghcr.io could not be reached, so the fetcher was not exercised against the registry the sample's "
                + $"blueprints name: {failure.Message}");

            throw;
        }
    }

    private async Task<ArtifactFetchException> FromTheRegistryRefusedAsync(ArtifactCoordinate coordinate)
    {
        try
        {
            await FromTheRegistryAsync(coordinate);
        }
        catch (ArtifactFetchException refusal)
        {
            return refusal;
        }

        Assert.Fail("The fetch succeeded, and was meant to be refused.");
        throw new UnreachableException();
    }

    /// <summary>
    /// The refusal a fetch ends in. Caught here rather than with <c>Assert.ThrowsExactlyAsync</c>, which would report
    /// an unreachable network — the inconclusive <see cref="FromTheRegistryAsync"/> raises — as the wrong exception.
    /// </summary>
    private async Task<ArtifactFetchException> RefusedAsync(ArtifactFetcher fetcher, ArtifactCoordinate coordinate)
    {
        try
        {
            await fetcher.FetchAsync(coordinate, _directory, ct: TestContext.CancellationToken);
        }
        catch (ArtifactFetchException refusal)
        {
            return refusal;
        }

        Assert.Fail("The fetch succeeded, and was meant to be refused.");
        throw new UnreachableException();
    }

    /// <summary>
    /// Whether the failure is the network rather than the thing under test.
    /// </summary>
    /// <remarks>
    /// Matched on the exception rather than by pinging first: a reachability check that passed and a fetch
    /// that then failed would report the fetch's failure as a defect, which is the case this exists for.
    /// </remarks>
    private static bool IsUnreachable(Exception failure)
    {
        for (var error = failure; error is not null; error = error.InnerException)
        {
            // A status is the registry answering — a private package's 401 is a finding, not an absent network.
            if (error is SocketException or HttpRequestException { StatusCode: null } or TaskCanceledException)
                return true;
        }

        return false;
    }
}
