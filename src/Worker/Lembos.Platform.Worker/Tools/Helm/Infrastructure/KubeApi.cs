using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using k8s;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// The few calls a chart's drift check makes to its cluster: which kinds it serves, an object as it is now, the objects
/// of a kind, and an object as applying the release's manifest would leave it. The last is asked as a dry run, which
/// changes nothing.
/// </summary>
/// <remarks>
/// <b>Raw requests through the Kubernetes client's own connection</b>, for two reasons. A chart may install any kind,
/// a custom resource among them, and the client's typed calls know only the built-in ones. And the dry run is sent as
/// the manifest's own YAML, so the cluster reads it exactly as helm's apply did. The client would send it as JSON that
/// it had written itself. The client still owns the connection: the kubeconfig the session wrote, its certificates,
/// its token.
/// </remarks>
internal sealed class KubeApi : IDisposable
{
    /// <summary>
    /// The field manager helm applies as. The dry run is helm's apply, so the server answers for helm's fields.
    /// </summary>
    public const string HelmFieldManager = "helm";

    private readonly Kubernetes _client;
    private readonly Dictionary<string, IReadOnlyList<ApiResource>> _discovered = new(StringComparer.Ordinal);

    private KubeApi(Kubernetes client) => _client = client;

    /// <summary>
    /// Reaches the cluster that the kubeconfig at <paramref name="kubeconfigPath"/> names, as the session wrote it.
    /// </summary>
    public static KubeApi Open(string kubeconfigPath) =>
        new(new Kubernetes(KubernetesClientConfiguration.BuildConfigFromConfigFile(kubeconfigPath)));

    /// <summary>
    /// One kind the cluster serves: what its objects are called in a path, and whether they live in a namespace.
    /// </summary>
    public sealed record ApiResource(string Group, string Version, string Kind, string Plural, bool Namespaced)
    {
        /// <summary>The path to the objects of this kind, or to one of them.</summary>
        public string PathOf(string? objectNamespace, string? name = null) =>
            (Group.Length == 0 ? $"api/{Version}" : $"apis/{Group}/{Version}")
            + (Namespaced && objectNamespace is not null ? $"/namespaces/{Uri.EscapeDataString(objectNamespace)}" : null)
            + $"/{Plural}"
            + (name is null ? null : $"/{Uri.EscapeDataString(name)}");
    }

    /// <summary>
    /// The kind that <paramref name="apiVersion"/> and <paramref name="kind"/> name; null where the cluster serves no
    /// such kind.
    /// </summary>
    public async Task<ApiResource?> ResourceOfAsync(string? apiVersion, string kind, CancellationToken ct)
    {
        var (group, version) = (apiVersion ?? "v1").Split('/') switch
        {
            [var only] => (string.Empty, only),
            [var named, var numbered] => (named, numbered),
            _ => (string.Empty, apiVersion ?? "v1")
        };

        var key = $"{group}/{version}";

        if (!_discovered.TryGetValue(key, out var resources))
        {
            var (status, body) = await SendAsync(
                HttpMethod.Get, group.Length == 0 ? $"api/{version}" : $"apis/{group}/{version}", content: null, ct);

            resources = status == HttpStatusCode.OK && body?["resources"] is JsonArray listed
                ? [
                    .. listed.OfType<JsonObject>()
                        // Subresources — a Deployment's scale, a Pod's log — share their kind and are not objects of it.
                        .Where(resource => resource["name"]?.GetValue<string>() is { } name && !name.Contains('/'))
                        .Select(resource => new ApiResource(
                            group, version, resource["kind"]!.GetValue<string>(), resource["name"]!.GetValue<string>(),
                            resource["namespaced"]?.GetValue<bool>() ?? true))
                ]
                : [];

            _discovered[key] = resources;
        }

        return resources.FirstOrDefault(resource => string.Equals(resource.Kind, kind, StringComparison.Ordinal));
    }

    /// <summary>The object at <paramref name="path"/> as it is now; null where there is none.</summary>
    /// <exception cref="InvalidOperationException">Where the cluster would not show it.</exception>
    public async Task<JsonObject?> GetAsync(string path, CancellationToken ct)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, path, content: null, ct);

        return status switch
        {
            HttpStatusCode.OK => body,
            HttpStatusCode.NotFound => null,
            _ => throw Refused("read", path, status, body)
        };
    }

    /// <summary>
    /// Every object at <paramref name="path"/>, each with its kind and API version added, because a list leaves them
    /// out.
    /// </summary>
    /// <exception cref="InvalidOperationException">Where the cluster would not list them.</exception>
    public async Task<IReadOnlyList<JsonObject>> ListAsync(string path, ApiResource resource, CancellationToken ct)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, path, content: null, ct);

        if (status != HttpStatusCode.OK)
            throw Refused("list", path, status, body);

        var apiVersion = resource.Group.Length == 0 ? resource.Version : $"{resource.Group}/{resource.Version}";

        return
        [
            .. (body?["items"] as JsonArray ?? []).OfType<JsonObject>().Select(item =>
            {
                item["apiVersion"] ??= apiVersion;
                item["kind"] ??= resource.Kind;
                return item;
            })
        ];
    }

    /// <summary>
    /// The object at <paramref name="path"/> as applying <paramref name="manifest"/> as helm would leave it. It is
    /// asked as a dry run, so nothing is written. The fields helm owns take the manifest's values, and a field that
    /// another owner changed is put back, as a forced apply would do.
    /// </summary>
    /// <returns>
    /// The object; or the cluster's refusal, which says why the manifest cannot be applied over the object as it is
    /// now, with the fields the refusal names.
    /// </returns>
    public async Task<(JsonObject? Applied, string? Refusal, IReadOnlyList<string> Fields)> ApplyDryRunAsync(
        string path, string manifest, CancellationToken ct)
    {
        var content = new StringContent(manifest, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/apply-patch+yaml");

        var (status, body) = await SendAsync(
            HttpMethod.Patch, $"{path}?dryRun=All&fieldManager={HelmFieldManager}&force=true", content, ct);

        if ((int)status is >= 200 and < 300)
            return (body, null, []);

        // A refusal the object itself causes — an immutable field changed under it, a value no longer valid, the namespace
        // it goes in gone — is what was found, so it is said, not thrown. Anything else is the cluster refusing the check.
        if (status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict or HttpStatusCode.BadRequest
            or HttpStatusCode.NotFound)
        {
            var fields = (body?["details"]?["causes"] as JsonArray ?? [])
                .Select(cause => cause?["field"]?.GetValue<string>())
                .OfType<string>()
                .Select(Pointer)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return (null, body?["message"]?.GetValue<string>() ?? $"refused with {(int)status}", fields);
        }

        throw Refused("compare", path, status, body);
    }

    public void Dispose() => _client.Dispose();

    private async Task<(HttpStatusCode Status, JsonObject? Body)> SendAsync(
        HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        // The base keeps any path a proxy puts before the API, which a relative URI would replace.
        using var request = new HttpRequestMessage(method, new Uri($"{_client.BaseUri.ToString().TrimEnd('/')}/{path}"))
        {
            Content = content
        };

        if (_client.Credentials is { } credentials)
            await credentials.ProcessHttpRequestAsync(request, ct);

        using var response = await _client.HttpClient.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);

        JsonObject? body;

        try
        {
            body = text.Length == 0 ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            body = null;
        }

        return (response.StatusCode, body);
    }

    /// <summary>A field as the cluster names it in a refusal — <c>spec.selector</c> — as a JSON pointer.</summary>
    private static string Pointer(string field) =>
        "/" + string.Join('/', field.Replace("[", ".", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal)
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(step => step.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)));

    private static InvalidOperationException Refused(string what, string path, HttpStatusCode status, JsonObject? body) =>
        new($"The cluster would not {what} {path}: {(int)status} {body?["message"]?.GetValue<string>() ?? status.ToString()}.");
}
