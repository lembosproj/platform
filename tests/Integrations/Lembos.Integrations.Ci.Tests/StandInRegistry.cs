using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// A registry holding one release of the program, as release.yml pushes it: one layer per runner platform,
/// titled with the file's name. Asks for no token, as a registry serving anonymous pulls does not.
/// </summary>
internal sealed class StandInRegistry : IDisposable
{
    private const string Repository = "/v2/lembosproj/platform/ci";

    private readonly HttpListener _listener = new();
    private int _requests;

    public StandInRegistry()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();

        Files = new[] { "lembos-ci-linux-x64", "lembos-ci-linux-arm64", "lembos-ci-win-x64.exe", "lembos-ci-win-arm64.exe" }
            .ToDictionary(file => file, file => Encoding.UTF8.GetBytes($"the program for {file}"));

        _listener.Prefixes.Add($"{Url}/");
        _listener.Start();
        _ = ServeAsync();
    }

    public string Url { get; }

    public IReadOnlyDictionary<string, byte[]> Files { get; }

    /// <summary>Serve each blob with bytes other than the ones its digest was taken over.</summary>
    public bool Tampered { get; init; }

    public int Requests => Volatile.Read(ref _requests);

    private static string Digest(byte[] bytes) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _requests);
            var (status, body) = Answer(context.Request.Url!.AbsolutePath);
            context.Response.StatusCode = (int)status;
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
    }

    private (HttpStatusCode Status, byte[] Body) Answer(string path)
    {
        if (path == "/v2/")
            return (HttpStatusCode.OK, "{}"u8.ToArray());

        if (path == $"{Repository}/manifests/0.3.0")
            return (HttpStatusCode.OK, JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 2,
                mediaType = "application/vnd.oci.image.manifest.v1+json",
                artifactType = "application/vnd.lembos.ci.v1",
                layers = Files.Select(file => new Dictionary<string, object>
                {
                    ["mediaType"] = "application/octet-stream",
                    ["digest"] = Digest(file.Value),
                    ["size"] = file.Value.Length,
                    ["annotations"] = new Dictionary<string, string> { ["org.opencontainers.image.title"] = file.Key }
                })
            }));

        var blob = Files.Values.FirstOrDefault(bytes => path == $"{Repository}/blobs/{Digest(bytes)}");
        return blob is null
            ? (HttpStatusCode.NotFound, [])
            : (HttpStatusCode.OK, Tampered ? [.. blob, .. "!"u8] : blob);
    }

    public void Dispose() => _listener.Close();
}
