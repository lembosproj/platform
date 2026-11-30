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
    [DataRow(Charts, "service", "1.0.0", "sha256:ffdd7c43750b88467d4b47559e1466214f6dba7c1bec210a2b14de03823631f6", "Chart.yaml")]
    [DataRow(Charts, "worker", "1.0.0", "sha256:cb103fa812b1fb1d4717b06054bee736f45a084f14f3a12e362cca051fe8ed90", "Chart.yaml")]
    [DataRow(Modules, "aws/postgres", "1.0.0", "sha256:0671a7682ce15a2eb2bb06b03746546ffa848907c20df426912825b78a9a129a", "main.tf")]
    [DataRow(Modules, "aws/redis", "1.0.0", "sha256:98cc6fbc3495d8014c5519b07ca6539b8dc8632594e453f913729c71c1a2b5d8", "main.tf")]
    [DataRow(Modules, "aws/landing-zone", "1.0.0", "sha256:1d476242aed53e5c7208019d905548d507039fd3865030414cb4a2dd329b44e7", "main.tf")]
    [DataRow(Modules, "aws/namespace", "1.0.0", "sha256:86dadf20abc675579e98a63ea2467035e441f0281b43fc7500f2d822287d5877", "main.tf")]
    [DataRow(Modules, "azure/postgres", "1.0.0", "sha256:b7d06b2fae75ab4a8ea1f6cef97cd761416f6e4b22279cfbc8e72e8047fe662e", "main.tf")]
    [DataRow(Modules, "azure/redis", "1.0.0", "sha256:f4a6de456907faf9277e4b33d6a58e2359c14a59a7a15e7f9f825ed05801d5eb", "main.tf")]
    [DataRow(Modules, "azure/landing-zone", "1.0.0", "sha256:a8c00c0a9dedfd9898f2d88b4a23801867bcb22ea68653e43b3aeb45f7e0a1c9", "main.tf")]
    [DataRow(Modules, "azure/namespace", "1.0.0", "sha256:b14406454ca6af4ad3a6faca200e6619f8bc35682fd78133ef6324e468f87d46", "main.tf")]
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
