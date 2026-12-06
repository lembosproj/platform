using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Fetching a blueprint's artifact from an OCI registry at the tag its version pinned — the same promises a git
/// fetch makes, over the distribution API.
/// </summary>
/// <remarks>
/// Against a registry played in process, because what is checked is the conversation — the token handshake, the
/// digest a tag resolves to, which layer is the content — and each format's archive, which a fixture can build
/// exactly as Helm, OpenTofu and ORAS publish them.
/// </remarks>
[TestClass]
public class OciArtifactFetcherTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Registry = "registry.test";

    private string _directory = null!;

    [TestInitialize]
    public void Setup() =>
        _directory = Path.Combine(Path.GetTempPath(), $"lembos-oci-{Guid.CreateVersion7():N}");

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    // Why: a chart is the one layer Helm pushes, packaged as a directory named after the chart — the module is that
    // directory, or helm is pointed at a folder holding a folder.
    [TestMethod]
    public async Task AHelmChart_IsPulledAndUnpackedToItsOwnDirectory()
    {
        // Given
        var registry = new FakeRegistry();
        var digest = registry.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer,
            TarGzip(("web-service/Chart.yaml", "name: web-service")));

        // When
        var fetched = await Fetcher(registry).FetchAsync(Chart("2.4.0"), _directory, ct: TestContext.CancellationToken);

        // Then
        Assert.AreEqual(digest, fetched.ResolvedDigest);
        Assert.AreEqual("web-service", Path.GetFileName(fetched.ModuleDirectory));
        Assert.IsTrue(File.Exists(Path.Combine(fetched.ModuleDirectory, "Chart.yaml")));
    }

    // Why: Terraform defines no OCI layout, and the two in use differ — OpenTofu's module package is one zip,
    // ORAS pushes a tarball. Both have to unpack to the module, told apart by media type alone.
    [TestMethod]
    [DataRow(OciArtifactFetcher.OpenTofuModuleLayer, "zip")]
    [DataRow("application/vnd.oci.image.layer.v1.tar+gzip", "tgz")]
    [DataRow("application/vnd.oci.image.layer.v1.tar", "tar")]
    public async Task ATerraformModule_IsUnpackedWhicheverWayItWasPushed(string mediaType, string format)
    {
        // Given
        var registry = new FakeRegistry();
        var files = ("main.tf", "variable \"name\" {}");
        registry.Publish("modules/eks-cluster", "1.0.0", mediaType, format switch
        {
            "zip" => Zip(files),
            "tgz" => TarGzip(files),
            _ => Tar(files)
        });

        // When
        var fetched = await Fetcher(registry).FetchAsync(
            Module("eks-cluster", "1.0.0"), _directory, ct: TestContext.CancellationToken);

        // Then
        Assert.IsTrue(File.Exists(Path.Combine(fetched.ModuleDirectory, "main.tf")));
    }

    // Why: the pin is a supply-chain control. A tag moved under a version meant to be immutable stops the run —
    // and is known from the HEAD alone, before anything is downloaded.
    [TestMethod]
    public async Task ATagThatMovedUnderItsPin_IsRefusedBeforeAnythingIsPulled()
    {
        // Given
        var registry = new FakeRegistry();
        var digest = registry.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer,
            TarGzip(("web-service/Chart.yaml", "name: web-service")));

        // When
        var refusal = await Assert.ThrowsExactlyAsync<ArtifactFetchException>(() => Fetcher(registry).FetchAsync(
            Chart("2.4.0", pinned: "sha256:" + new string('0', 64)), _directory, ct: TestContext.CancellationToken));

        // Then
        Assert.AreEqual(ArtifactFetchFailure.DigestMismatch, refusal.Failure);
        Assert.AreEqual(digest, refusal.ResolvedDigest);
        Assert.DoesNotContain(request => request.Contains("/blobs/", StringComparison.Ordinal), registry.Requests);
    }

    // Why: a missing tag and an unreachable registry are different findings with different fixes; the check
    // records them apart.
    [TestMethod]
    public async Task AMissingTag_IsReferenceNotFound()
    {
        var registry = new FakeRegistry();

        var refusal = await Assert.ThrowsExactlyAsync<ArtifactFetchException>(() => Fetcher(registry).FetchAsync(
            Chart("9.9.9"), _directory, ct: TestContext.CancellationToken));

        Assert.AreEqual(ArtifactFetchFailure.ReferenceNotFound, refusal.Failure);
    }

    // Why: a check runs on every save and on a schedule; resolving the tag answers it, so nothing is downloaded.
    [TestMethod]
    public async Task ACheck_IsAnsweredByTheTagsDigestAlone()
    {
        var registry = new FakeRegistry();
        var digest = registry.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer,
            TarGzip(("web-service/Chart.yaml", "name: web-service")));

        var inspected = await Fetcher(registry).InspectAsync(Chart("2.4.0"), _directory, ct: TestContext.CancellationToken);

        Assert.AreEqual(digest, inspected.ResolvedDigest);
        Assert.DoesNotContain(request => request.Contains("/blobs/", StringComparison.Ordinal), registry.Requests);
    }

    // Why: a version pinned to a directory that is not in the artifact passes a digest check and fails every run.
    [TestMethod]
    public async Task APathTheArtifactDoesNotHold_IsRefused()
    {
        var registry = new FakeRegistry();
        registry.Publish("modules/bundle", "1.0.0", "application/vnd.oci.image.layer.v1.tar+gzip",
            TarGzip(("eks-cluster/main.tf", "")));

        var coordinate = new ArtifactCoordinate("Oci", $"oci://{Registry}/modules", "bundle", "1.0.0", null, "rds");

        var refusal = await Assert.ThrowsExactlyAsync<ArtifactFetchException>(() =>
            Fetcher(registry).InspectAsync(coordinate, _directory, ct: TestContext.CancellationToken));

        Assert.AreEqual(ArtifactFetchFailure.PathNotFound, refusal.Failure);
    }

    // Why: a credential is presented only to a registry that asks, as for git — and when it asks, through its own
    // token handshake, so the credential leaves for the realm and never rides on every request.
    [TestMethod]
    public async Task ACredential_IsPresentedOnlyWhenTheRegistryAsks()
    {
        // Given
        var open = new FakeRegistry();
        open.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer, TarGzip(("web-service/Chart.yaml", "")));

        var guarded = new FakeRegistry { RequireToken = true };
        guarded.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer, TarGzip(("web-service/Chart.yaml", "")));

        var credential = new HttpsArtifactCredential("robot", "s3cret");
        var presentedToOpen = 0;
        var presentedToGuarded = 0;

        // When
        await Fetcher(open).FetchAsync(Chart("2.4.0"), _directory, credential, TestContext.CancellationToken,
            () => presentedToOpen++);
        await Fetcher(guarded).FetchAsync(Chart("2.4.0"), Path.Combine(_directory, "guarded"), credential,
            TestContext.CancellationToken, () => presentedToGuarded++);

        // Then
        Assert.AreEqual(0, presentedToOpen);
        Assert.AreEqual(1, presentedToGuarded);
        Assert.AreEqual("Basic " + Convert.ToBase64String("robot:s3cret"u8.ToArray()), guarded.TokenAuthorization);
        Assert.DoesNotContain(request => request.Contains("Basic", StringComparison.Ordinal)
                                                       && !request.Contains("/token", StringComparison.Ordinal), guarded.Requests);
    }

    // Why: a module's download failed with "requires authentication (401)" though the session had its token. A retry
    // after a slow attempt reached the registry without it: the redirect a blob is served through had taken it off.
    [TestMethod]
    public async Task ARefusalAfterTheSessionWasAuthorised_IsAskedAgainOnce()
    {
        // Given
        var registry = new FakeRegistry { RequireToken = true, RefuseFirstBlob = true };
        registry.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer, TarGzip(("web-service/Chart.yaml", "")));

        // When
        var fetched = await Fetcher(registry).FetchAsync(Chart("2.4.0"), _directory, ct: TestContext.CancellationToken);

        // Then
        Assert.IsTrue(File.Exists(Path.Combine(fetched.ModuleDirectory, "Chart.yaml")));
        Assert.HasCount(2, registry.Requests.Where(request => request.Contains("/blobs/", StringComparison.Ordinal)));
    }

    // Why: content is what was published only if its bytes are the digest the manifest names; anything else is
    // refused rather than run.
    [TestMethod]
    public async Task ContentThatIsNotItsDigest_IsRefused()
    {
        var registry = new FakeRegistry();
        registry.Publish("charts/web-service", "2.4.0", OciArtifactFetcher.HelmChartLayer, TarGzip(("web-service/Chart.yaml", "")));
        registry.TamperBlobs = true;

        var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            Fetcher(registry).FetchAsync(Chart("2.4.0"), _directory, ct: TestContext.CancellationToken));

        Assert.Contains("is not sha256:", refusal.Message);
    }

    // Why: the fake registry plays the conversation as this fetcher understands it; a public registry is the check
    // that the understanding is right — an anonymous token handshake, a real chart's layer. Inconclusive offline.
    [TestMethod]
    public async Task APublicChart_IsPulledFromARealRegistry()
    {
        var coordinate = new ArtifactCoordinate("Oci", "ghcr.io/stefanprodan/charts", "podinfo", "6.5.4", null, null);
        var fetcher = new ArtifactFetcher(
            NullLogger<ArtifactFetcher>.Instance,
            new OciArtifactFetcher(new Network(), NullLogger<OciArtifactFetcher>.Instance));

        FetchedArtifact fetched;

        try
        {
            fetched = await fetcher.FetchAsync(coordinate, _directory, ct: TestContext.CancellationToken);
        }
        catch (HttpRequestException unreachable)
        {
            Assert.Inconclusive($"ghcr.io could not be reached, so no real registry was tried: {unreachable.Message}");
            return;
        }

        Assert.StartsWith("sha256:", fetched.ResolvedDigest);
        Assert.Contains(
            "name: podinfo",
            await File.ReadAllTextAsync(Path.Combine(fetched.ModuleDirectory, "Chart.yaml"), TestContext.CancellationToken));
    }

    private sealed class Network : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    // ── The registry ──

    private static ArtifactCoordinate Chart(string tag, string? pinned = null) =>
        new("Oci", $"oci://{Registry}/charts", "web-service", tag, pinned, null);

    private static ArtifactCoordinate Module(string name, string tag) =>
        new("Oci", $"{Registry}/modules", name, tag, null, null);

    private static ArtifactFetcher Fetcher(FakeRegistry registry) =>
        new(NullLogger<ArtifactFetcher>.Instance,
            new OciArtifactFetcher(new Clients(registry), NullLogger<OciArtifactFetcher>.Instance));

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>
    /// A registry: manifests by tag and digest, blobs by digest, and — when asked to — a bearer challenge answered by
    /// a token realm of its own.
    /// </summary>
    private sealed class FakeRegistry : HttpMessageHandler
    {
        private const string Token = "pull-token";

        private readonly Dictionary<string, byte[]> _manifests = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);

        public bool RequireToken { get; init; }

        public bool TamperBlobs { get; set; }

        /// <summary>Refuses the first download of a blob, token or not, as a request that lost its token was.</summary>
        public bool RefuseFirstBlob { get; set; }

        public string? TokenAuthorization { get; private set; }

        public List<string> Requests { get; } = [];

        /// <summary>Pushes one layer under a tag, and returns the manifest's digest.</summary>
        public string Publish(string repository, string tag, string mediaType, byte[] content)
        {
            var layer = OciArtifactFetcher.Sha256(content);
            _blobs[layer] = content;

            var manifest = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["schemaVersion"] = 2,
                ["mediaType"] = "application/vnd.oci.image.manifest.v1+json",
                ["config"] = new JsonObject
                {
                    ["mediaType"] = "application/vnd.oci.empty.v1+json",
                    ["digest"] = OciArtifactFetcher.Sha256([.. "{}"u8]),
                    ["size"] = 2
                },
                ["layers"] = new JsonArray(new JsonObject
                {
                    ["mediaType"] = mediaType,
                    ["digest"] = layer,
                    ["size"] = content.Length
                })
            }.ToJsonString());

            var digest = OciArtifactFetcher.Sha256(manifest);
            _manifests[$"{repository}:{tag}"] = manifest;
            _manifests[$"{repository}:{digest}"] = manifest;
            return digest;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Requests.Add($"{request.Method} {uri.AbsolutePath} {request.Headers.Authorization}");

            if (uri.Host == "auth.test")
            {
                TokenAuthorization = request.Headers.Authorization?.ToString();
                return Answer(HttpStatusCode.OK, Encoding.UTF8.GetBytes($$"""{"token":"{{Token}}"}"""));
            }

            if (RequireToken && request.Headers.Authorization?.ToString() != $"Bearer {Token}")
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(
                    "Bearer", $"realm=\"https://auth.test/token\",service=\"{Registry}\""));
                return Task.FromResult(challenge);
            }

            var path = uri.AbsolutePath["/v2/".Length..];

            if (path.Contains("/manifests/", StringComparison.Ordinal))
            {
                var at = path.LastIndexOf("/manifests/", StringComparison.Ordinal);
                var key = $"{path[..at]}:{path[(at + "/manifests/".Length)..]}";

                if (!_manifests.TryGetValue(key, out var manifest))
                    return Answer(HttpStatusCode.NotFound, []);

                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(request.Method == HttpMethod.Head ? [] : manifest)
                };
                response.Headers.Add("Docker-Content-Digest", OciArtifactFetcher.Sha256(manifest));
                return Task.FromResult(response);
            }

            var blob = path[(path.LastIndexOf("/blobs/", StringComparison.Ordinal) + "/blobs/".Length)..];

            if (RefuseFirstBlob)
            {
                RefuseFirstBlob = false;
                var refused = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                refused.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(
                    "Bearer", $"realm=\"https://auth.test/token\",service=\"{Registry}\""));
                return Task.FromResult(refused);
            }

            return _blobs.TryGetValue(blob, out var bytes)
                ? Answer(HttpStatusCode.OK, TamperBlobs ? [.. bytes, 0] : bytes)
                : Answer(HttpStatusCode.NotFound, []);
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status, byte[] body) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
    }

    // ── Archives, as each format publishes them ──

    private static byte[] Tar(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();

        using (var writer = new TarWriter(stream, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text))
                });
            }
        }

        return stream.ToArray();
    }

    private static byte[] TarGzip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();

        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(Tar(files));

        return stream.ToArray();
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();

        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return stream.ToArray();
    }
}
