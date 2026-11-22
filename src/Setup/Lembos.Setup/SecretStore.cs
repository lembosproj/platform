using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Setup;

/// <summary>A Secret as it exists in the cluster: its type and its decoded data.</summary>
internal sealed record StoredSecret(string Type, IReadOnlyDictionary<string, string> Data);

/// <summary>Where Secrets are read and written. The cluster in production; a dictionary in tests.</summary>
internal interface ISecretStore
{
    Task<StoredSecret?> GetAsync(string name, CancellationToken cancellationToken);

    Task CreateAsync(
        string name,
        string type,
        IReadOnlyDictionary<string, string> data,
        IReadOnlyDictionary<string, string> labels,
        CancellationToken cancellationToken);

    /// <summary>Adds or replaces the given keys and leaves every other key as it was.</summary>
    Task MergeAsync(string name, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken);
}

/// <summary>
/// Secrets in the namespace this pod runs in, through the API server, as the pod's own service account.
/// </summary>
/// <remarks>
/// Three calls, written out rather than taken from a client library: a GET, a POST and a JSON merge patch.
/// The merge patch is the reason: it adds the keys this run produced and cannot remove a key it did not mention.
/// So a key that someone added by hand survives every run.
/// </remarks>
internal sealed class KubernetesSecretStore : ISecretStore, IDisposable
{
    private const string ServiceAccountDirectory = "/var/run/secrets/kubernetes.io/serviceaccount";

    private readonly HttpClient _client;
    private readonly string _namespace;

    private KubernetesSecretStore(HttpClient client, string @namespace)
    {
        _client = client;
        _namespace = @namespace;
    }

    public static KubernetesSecretStore InCluster()
    {
        var host = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST")
                   ?? throw new InvalidOperationException(
                       "KUBERNETES_SERVICE_HOST is not set. This tool runs as a Job inside the cluster it configures.");
        var port = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_PORT") ?? "443";

        var token = File.ReadAllText(Path.Combine(ServiceAccountDirectory, "token")).Trim();
        var @namespace = File.ReadAllText(Path.Combine(ServiceAccountDirectory, "namespace")).Trim();
        var authority = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(ServiceAccountDirectory, "ca.crt"));

        var handler = new HttpClientHandler
        {
            // The API server is addressed by its cluster IP. A proxy configured for the pod's outbound traffic
            // would be asked to reach an address only the cluster can.
            UseProxy = false,

            // The cluster's own CA and nothing else: the system store does not know it, and trusting the
            // system store as well would accept any public certificate for the API server's address.
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null)
                    return false;

                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(authority);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

                return chain.Build(certificate);
            }
        };

        var baseAddress = host.Contains(':', StringComparison.Ordinal) ? $"https://[{host}]:{port}" : $"https://{host}:{port}";

        var client = new HttpClient(handler) { BaseAddress = new Uri(baseAddress) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new KubernetesSecretStore(client, @namespace);
    }

    public async Task<StoredSecret?> GetAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await _client.GetAsync(SecretPath(name), cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound)
            return null;

        await EnsureSuccessAsync(response, $"read Secret {name}", cancellationToken);

        var secret = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)
                     ?? throw new InvalidOperationException($"The API server returned an empty body for Secret {name}.");

        var data = (secret["data"] as JsonObject ?? [])
            .ToDictionary(
                entry => entry.Key,
                entry => Encoding.UTF8.GetString(Convert.FromBase64String(entry.Value!.GetValue<string>())),
                StringComparer.Ordinal);

        return new StoredSecret(secret["type"]?.GetValue<string>() ?? "Opaque", data);
    }

    public async Task CreateAsync(
        string name,
        string type,
        IReadOnlyDictionary<string, string> data,
        IReadOnlyDictionary<string, string> labels,
        CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["apiVersion"] = "v1",
            ["kind"] = "Secret",
            ["metadata"] = new JsonObject
            {
                ["name"] = name,
                ["labels"] = new JsonObject(labels.Select(label =>
                    KeyValuePair.Create(label.Key, (JsonNode?)JsonValue.Create(label.Value))))
            },
            ["type"] = type,
            ["data"] = Encode(data)
        };

        using var response = await _client.PostAsJsonAsync($"api/v1/namespaces/{_namespace}/secrets", body, cancellationToken);

        await EnsureSuccessAsync(response, $"create Secret {name}", cancellationToken);
    }

    public async Task MergeAsync(string name, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken)
    {
        var patch = new JsonObject { ["data"] = Encode(data) };

        using var content = new StringContent(patch.ToJsonString(), Encoding.UTF8, "application/merge-patch+json");
        using var response = await _client.PatchAsync(SecretPath(name), content, cancellationToken);

        await EnsureSuccessAsync(response, $"update Secret {name}", cancellationToken);
    }

    public void Dispose() => _client.Dispose();

    private string SecretPath(string name) => $"api/v1/namespaces/{_namespace}/secrets/{Uri.EscapeDataString(name)}";

    private static JsonObject Encode(IReadOnlyDictionary<string, string> data) =>
        new(data.Select(entry => KeyValuePair.Create(
            entry.Key, (JsonNode?)JsonValue.Create(Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.Value))))));

    /// <summary>
    /// Fails with the API server's own message, which is the part that says which permission is missing.
    /// </summary>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var status = await response.Content.ReadAsStringAsync(cancellationToken);
        string? message = null;

        try
        {
            message = JsonNode.Parse(status)?["message"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            // Not a Status object; the raw body below is all there is.
        }

        throw new InvalidOperationException(
            $"Could not {operation}: {(int)response.StatusCode} {response.ReasonPhrase}. {message ?? status}");
    }
}
