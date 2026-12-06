using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Execution.Artifacts;

/// <summary>
/// Fetches a blueprint version's artifact from an OCI registry, over the distribution API, at exactly the reference
/// it pins — the registry-side half of <see cref="ArtifactFetcher"/>.
/// </summary>
/// <remarks>
/// <b>The same promises as a git fetch.</b> The tag resolves to a manifest digest by <c>HEAD</c> before anything is
/// downloaded. So pinning and mismatch detection work as they do for a commit: a pinned digest that the tag no longer
/// resolves to is refused. A check stops there unless it must look inside to find a path. A tool step pulls the one
/// content layer, checks it against the digest that the manifest names, and unpacks it.
/// <para>
/// <b>Which layer is the content</b> is read from its media type, because the formats in use disagree. A Helm chart
/// is <c>application/vnd.cncf.helm.chart.content.v1.tar+gzip</c>. An OpenTofu module package is one
/// <c>archive/zip</c> layer. A module pushed with ORAS is a tarball, gzipped or not. In a manifest with one layer,
/// that layer is the content, whatever its media type.
/// </para>
/// <para>
/// The credential is the one issued against the version, as for git. It is presented only when the registry asks
/// for it, through its token handshake or as basic credentials.
/// </para>
/// </remarks>
internal sealed class OciArtifactFetcher(IHttpClientFactory clients, ILogger<OciArtifactFetcher> logger)
{
    public const string HttpClientName = "oci-registry";

    internal const string HelmChartLayer = "application/vnd.cncf.helm.chart.content.v1.tar+gzip";
    internal const string OpenTofuModuleLayer = "archive/zip";

    private const string OciManifest = "application/vnd.oci.image.manifest.v1+json";
    private const string OciIndex = "application/vnd.oci.image.index.v1+json";
    private const string DockerManifest = "application/vnd.docker.distribution.manifest.v2+json";

    /// <summary>The largest content layer that is accepted. A module or a chart is kilobytes.</summary>
    private const long MaxLayerBytes = 256L * 1024 * 1024;

    public Task<FetchedArtifact> FetchAsync(
        ArtifactCoordinate coordinate,
        string intoDirectory,
        ArtifactCredential? credential,
        Action? presented,
        CancellationToken ct) =>
        FetchAsync(coordinate, intoDirectory, credential, presented, unpack: true, ct);

    public Task<FetchedArtifact> InspectAsync(
        ArtifactCoordinate coordinate,
        string scratchDirectory,
        ArtifactCredential? credential,
        Action? presented,
        CancellationToken ct) =>
        FetchAsync(coordinate, scratchDirectory, credential, presented, unpack: false, ct);

    private async Task<FetchedArtifact> FetchAsync(
        ArtifactCoordinate coordinate,
        string directory,
        ArtifactCredential? credential,
        Action? presented,
        bool unpack,
        CancellationToken ct)
    {
        if (credential is SshArtifactCredential)
        {
            throw new InvalidOperationException(
                $"{coordinate.Location} is a registry, and the credential issued for it is an SSH key. A registry "
                + "takes a token: give a token credential this registry's prefix.");
        }

        var registry = Registry.Of(coordinate);
        var session = new Session(clients.CreateClient(HttpClientName), registry, credential as HttpsArtifactCredential, presented);

        logger.LogInformation("Resolving {Reference} in {Repository}", coordinate.Reference, registry.Display);

        var digest = await session.ResolveAsync(coordinate.Reference.Trim(), ct);
        EnsurePinned(coordinate, digest);

        // The digest has answered everything a check without a path asks: the tag exists, and names what the
        // version pinned. Nothing more is downloaded.
        if (!unpack && string.IsNullOrWhiteSpace(coordinate.Path))
            return new FetchedArtifact(directory, digest);

        var manifest = await session.ManifestAsync(digest, ct);
        var layer = ContentLayer(manifest, registry.Display, coordinate.Reference);

        logger.LogInformation(
            "Pulling {MediaType} layer {Digest} of {Repository}", layer.MediaType, layer.Digest, registry.Display);

        Directory.CreateDirectory(directory);
        var root = await session.UnpackAsync(layer, directory, ct);

        var module = string.IsNullOrWhiteSpace(coordinate.Path) ? root : Path.Combine(root, coordinate.Path.Trim('/'));

        if (!Directory.Exists(module))
        {
            throw new ArtifactFetchException(
                ArtifactFetchFailure.PathNotFound,
                $"'{coordinate.Path}' does not exist in {registry.Display} at {coordinate.Reference}.",
                digest);
        }

        return new FetchedArtifact(module, digest);
    }

    private static void EnsurePinned(ArtifactCoordinate coordinate, string resolved)
    {
        if (coordinate.Digest is { Length: > 0 } pinned
            && !string.Equals(pinned, resolved, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArtifactFetchException(
                ArtifactFetchFailure.DigestMismatch,
                $"'{coordinate.Reference}' resolves to {resolved}, but this version pins {pinned}. "
                + "The artifact moved under a reference meant to be immutable.",
                resolved);
        }
    }

    /// <summary>One layer of a manifest: what it is and where its bytes are.</summary>
    internal sealed record Layer(string MediaType, string Digest, long Size);

    /// <summary>The layer holding the module or the chart, by what each format calls it.</summary>
    internal static Layer ContentLayer(JsonObject manifest, string repository, string reference)
    {
        if (manifest["manifests"] is JsonArray)
        {
            throw new InvalidOperationException(
                $"{repository} at {reference} is an index of several manifests, not one artifact. Point the version "
                + "at the artifact's own digest or tag.");
        }

        var layers = (manifest["layers"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(layer => new Layer(
                layer["mediaType"]?.ToString() ?? string.Empty,
                layer["digest"]?.ToString() ?? string.Empty,
                layer["size"]?.GetValue<long>() ?? 0))
            .ToList();

        if (layers.Count == 1)
            return layers[0];

        return layers.FirstOrDefault(layer => layer.MediaType == HelmChartLayer)
            ?? layers.FirstOrDefault(layer => layer.MediaType == OpenTofuModuleLayer)
            ?? layers.FirstOrDefault(layer => ArchiveMediaTypes.Of(layer.MediaType) is not null)
            ?? throw new InvalidOperationException(
                $"{repository} at {reference} holds no layer a chart or a module is published as — "
                + $"found {(layers.Count == 0 ? "none" : string.Join(", ", layers.Select(layer => layer.MediaType)))}.");
    }

    /// <summary>How a layer is unpacked, from its media type.</summary>
    internal enum Archive
    {
        TarGzip,
        Tar,
        Zip
    }

    /// <summary>Where a registry is and which repository in it, from a coordinate.</summary>
    /// <param name="Scheme"><c>https</c>, or <c>http</c> where the location says so — a registry on a laptop.</param>
    private sealed record Registry(string Scheme, string Host, string Repository)
    {
        public string Display => $"{Host}/{Repository}";

        public static Registry Of(ArtifactCoordinate coordinate)
        {
            var location = coordinate.Location.Trim();
            var scheme = location.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "http" : "https";

            foreach (var prefix in new[] { "oci://", "https://", "http://" })
            {
                if (location.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    location = location[prefix.Length..];
            }

            var parts = location.TrimEnd('/').Split('/', 2);
            var repository = string.Join('/',
                new[] { parts.Length > 1 ? parts[1] : null, coordinate.Package?.Trim('/') }
                    .Where(part => !string.IsNullOrWhiteSpace(part)));

            return new Registry(scheme, parts[0], repository);
        }
    }

    /// <summary>
    /// One conversation with a registry: the authorisation it asks for, obtained once and reused for every request.
    /// </summary>
    private sealed class Session(
        HttpClient client,
        Registry registry,
        HttpsArtifactCredential? credential,
        Action? presented)
    {
        private AuthenticationHeaderValue? _authorization;

        private string Url(string path) => $"{registry.Scheme}://{registry.Host}/v2/{registry.Repository}/{path}";

        /// <summary>The manifest digest a tag names — by <c>HEAD</c>, so nothing is downloaded to learn it.</summary>
        public async Task<string> ResolveAsync(string reference, CancellationToken ct)
        {
            if (reference.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                return reference.ToLowerInvariant();

            using var head = await SendAsync(HttpMethod.Head, Url($"manifests/{reference}"), Manifests, ct);

            if (head.StatusCode == HttpStatusCode.NotFound)
            {
                throw new ArtifactFetchException(
                    ArtifactFetchFailure.ReferenceNotFound,
                    $"'{reference}' is not a tag of {registry.Display}.");
            }

            EnsureAnswered(head, $"resolving '{reference}'");

            if (head.Headers.TryGetValues("Docker-Content-Digest", out var digests) && digests.FirstOrDefault() is { } digest)
                return digest.ToLowerInvariant();

            // A registry that answers HEAD without the digest is answered by the manifest itself.
            using var get = await SendAsync(HttpMethod.Get, Url($"manifests/{reference}"), Manifests, ct);
            EnsureAnswered(get, $"reading '{reference}'");
            return Sha256(await get.Content.ReadAsByteArrayAsync(ct));
        }

        public async Task<JsonObject> ManifestAsync(string digest, CancellationToken ct)
        {
            using var response = await SendAsync(HttpMethod.Get, Url($"manifests/{digest}"), Manifests, ct);
            EnsureAnswered(response, $"reading the manifest {digest}");

            var body = await response.Content.ReadAsByteArrayAsync(ct);

            if (!string.Equals(Sha256(body), digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{registry.Display} served a manifest that is not {digest}.");

            return JsonNode.Parse(body) as JsonObject
                ?? throw new InvalidOperationException($"{registry.Display} served a manifest that is not JSON.");
        }

        /// <summary>
        /// Downloads the layer, checks that it is the bytes the manifest names, and unpacks it. Returns the directory
        /// that the content is rooted at: a chart's own directory when the archive holds exactly one directory.
        /// </summary>
        public async Task<string> UnpackAsync(Layer layer, string directory, CancellationToken ct)
        {
            var archive = ArchiveMediaTypes.Of(layer.MediaType)
                ?? throw new InvalidOperationException(
                    $"{registry.Display} publishes its content as {layer.MediaType}, which is not an archive the "
                    + "platform unpacks: a gzipped tar, a tar, or a zip.");

            if (layer.Size > MaxLayerBytes)
            {
                throw new InvalidOperationException(
                    $"{registry.Display}'s content is {layer.Size / (1024 * 1024)} MB, which is more than a chart or "
                    + "a module is. Refused rather than downloaded.");
            }

            using var response = await SendAsync(HttpMethod.Get, Url($"blobs/{layer.Digest}"), accept: null, ct);
            EnsureAnswered(response, $"downloading {layer.Digest}");

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);

            if (!string.Equals(Sha256(bytes), layer.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{registry.Display} served content that is not {layer.Digest}.");

            var target = Path.Combine(directory, "content");
            Directory.CreateDirectory(target);

            using (var stream = new MemoryStream(bytes))
            {
                switch (archive)
                {
                    case Archive.Zip:
                        ZipFile.ExtractToDirectory(stream, target, overwriteFiles: true);
                        break;

                    case Archive.TarGzip:
                        await using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
                            await TarFile.ExtractToDirectoryAsync(gzip, target, overwriteFiles: true, ct);
                        break;

                    default:
                        await TarFile.ExtractToDirectoryAsync(stream, target, overwriteFiles: true, ct);
                        break;
                }
            }

            // A chart is packaged as one directory named after it; the module is that directory.
            var entries = Directory.GetFileSystemEntries(target);
            return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : target;
        }

        private static readonly string[] Manifests = [OciManifest, DockerManifest, OciIndex];

        /// <summary>
        /// A request, authorised the way the registry asks: nothing where it asks for nothing, a token from its realm
        /// where it challenges with one, the credential itself where it asks for basic.
        /// </summary>
        /// <remarks>
        /// Every refusal is answered once, with authorisation asked for again and a new request, even after the session
        /// was authorised. A blob is served through a redirect, which takes the authorisation off the request it
        /// follows. A retry of that request after a slow attempt then reached the registry without the token, and the
        /// registry refused it though the token stood. A refusal of the new request is the registry's answer.
        /// </remarks>
        private async Task<HttpResponseMessage> SendAsync(
            HttpMethod method,
            string url,
            string[]? accept,
            CancellationToken ct)
        {
            var response = await client.SendAsync(Request(method, url, accept), ct);

            if (response.StatusCode != HttpStatusCode.Unauthorized)
                return response;

            var challenge = response.Headers.WwwAuthenticate.FirstOrDefault();
            response.Dispose();

            _authorization = await AuthoriseAsync(challenge, ct);

            return await client.SendAsync(Request(method, url, accept), ct);
        }

        private HttpRequestMessage Request(HttpMethod method, string url, string[]? accept)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = _authorization;

            foreach (var type in accept ?? [])
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(type));

            return request;
        }

        private async Task<AuthenticationHeaderValue?> AuthoriseAsync(AuthenticationHeaderValue? challenge, CancellationToken ct)
        {
            if (challenge is { Scheme: "Basic" })
                return Basic();

            if (challenge is not { Scheme: "Bearer", Parameter: { } parameters })
                return null;

            var fields = SourceAccessProbe.ParseChallenge(parameters);
            var realm = fields.GetValueOrDefault("realm")
                ?? throw new InvalidOperationException($"{registry.Host} asked for a token without saying where to get one.");

            var query = new List<string>();
            if (fields.GetValueOrDefault("service") is { } service)
                query.Add($"service={Uri.EscapeDataString(service)}");
            query.Add($"scope={Uri.EscapeDataString(fields.GetValueOrDefault("scope") ?? $"repository:{registry.Repository}:pull")}");

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{realm}?{string.Join('&', query)}");
            request.Headers.Authorization = Basic();

            using var response = await client.SendAsync(request, ct);
            EnsureAnswered(response, "asking for a pull token");

            var token = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) is JsonObject body
                ? body["token"]?.ToString() ?? body["access_token"]?.ToString()
                : null;

            return token is null
                ? throw new InvalidOperationException($"{registry.Host} answered the token request with no token.")
                : new AuthenticationHeaderValue("Bearer", token);
        }

        /// <summary>
        /// The credential as basic authorisation. It is presented, and reported as presented, only when the registry
        /// asked for one.
        /// </summary>
        private AuthenticationHeaderValue? Basic()
        {
            if (credential is null)
                return null;

            presented?.Invoke();
            return new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Secret}")));
        }

        /// <summary>
        /// Refuses a response in which the registry sent something other than the artifact. The message uses words
        /// that <c>ArtifactProbe.Classify</c> sorts: an authentication refusal, a missing repository, or anything else
        /// with its status.
        /// </summary>
        private void EnsureAnswered(HttpResponseMessage response, string doing)
        {
            if (response.IsSuccessStatusCode)
                return;

            var status = (int)response.StatusCode;

            throw new InvalidOperationException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => credential is null
                    ? $"{registry.Display} requires authentication ({status}) when {doing}."
                    : $"{registry.Display} refused the credentials ({status}) when {doing}.",
                HttpStatusCode.NotFound => $"{registry.Display} was not found ({status}) when {doing}.",
                _ => $"{registry.Display} answered {status} when {doing}."
            });
        }
    }

    internal static string Sha256(byte[] bytes) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";

}

internal static class ArchiveMediaTypes
{
    /// <summary>How a layer of this media type is unpacked, or null where it is not an archive.</summary>
    public static OciArtifactFetcher.Archive? Of(string mediaType) =>
        mediaType switch
        {
            _ when mediaType.EndsWith("zip", StringComparison.OrdinalIgnoreCase)
                   && !mediaType.EndsWith("gzip", StringComparison.OrdinalIgnoreCase) => OciArtifactFetcher.Archive.Zip,
            _ when mediaType.EndsWith("tar+gzip", StringComparison.OrdinalIgnoreCase)
                   || mediaType.EndsWith("tar.gz", StringComparison.OrdinalIgnoreCase)
                   || mediaType.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
                   || mediaType.EndsWith("gzip", StringComparison.OrdinalIgnoreCase) => OciArtifactFetcher.Archive.TarGzip,
            _ when mediaType.EndsWith("tar", StringComparison.OrdinalIgnoreCase) => OciArtifactFetcher.Archive.Tar,
            _ => null
        };
}
