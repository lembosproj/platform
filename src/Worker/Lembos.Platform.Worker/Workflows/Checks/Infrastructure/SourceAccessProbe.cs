using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using LibGit2Sharp;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>Presents a credential to a source it opens and reports whether the host accepted it.</summary>
/// <remarks>
/// The credential is sent with the first request, not on a challenge (ADR018). The client carries no service-account
/// token, because the hosts it talks to are somebody else's and must never receive one.
/// </remarks>
internal sealed class SourceAccessProbe(IHttpClientFactory clients)
{
    public const string HttpClientName = "source-access-checks";

    /// <summary>Presents whichever type of credential was issued, over its own transport.</summary>
    /// <param name="urlPrefixes">Every prefix the credential opens, which a git host's API is asked about.</param>
    public Task<ProbeResult> ProbeAsync(
        string sourceType,
        IReadOnlyList<string> urlPrefixes,
        string address,
        bool namedByBlueprint,
        ArtifactCredential credential,
        CancellationToken ct) =>
        credential switch
        {
            SshArtifactCredential ssh => Task.Factory.StartNew(
                () => ProbeSsh(address, namedByBlueprint, ssh),
                ct,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default),
            HttpsArtifactCredential https => ProbeAsync(
                sourceType, urlPrefixes, address, namedByBlueprint, https.Username, https.Secret, ct),
            _ => Task.FromResult(new ProbeResult(VerificationStatus.Misconfigured, "Nothing was issued to present."))
        };

    /// <summary>
    /// Asks the git host's own API about a token, where this knows the API: whether it is accepted, and whether it can
    /// see each prefix. Otherwise presents the token where a fetch would present it.
    /// </summary>
    /// <param name="namedByBlueprint">
    /// Whether <paramref name="address"/> is a source a blueprint fetches, rather than the credential's prefix, which
    /// may name an organisation that no server answers for.
    /// </param>
    public async Task<ProbeResult> ProbeAsync(
        string sourceType,
        IReadOnlyList<string> urlPrefixes,
        string address,
        bool namedByBlueprint,
        string username,
        string secret,
        CancellationToken ct)
    {
        var client = clients.CreateClient(HttpClientName);
        var basic = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{secret}")));

        try
        {
            if (string.Equals(sourceType, "Oci", StringComparison.OrdinalIgnoreCase))
                return await ProbeRegistryAsync(client, address, basic, ct);

            return await GitHostApi.ProbeAsync(client, new Uri(address).Host, urlPrefixes, secret, ct)
                ?? await ProbeGitAsync(client, address, namedByBlueprint, basic, ct);
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"{address} did not answer: {Probes.Innermost(error)}");
        }
    }

    /// <summary>
    /// The smart-HTTP reference advertisement: the first request every <c>git clone</c> makes, and the cheapest one a
    /// git server authenticates.
    /// </summary>
    private static async Task<ProbeResult> ProbeGitAsync(
        HttpClient client,
        string address,
        bool namedByBlueprint,
        AuthenticationHeaderValue basic,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{address.TrimEnd('/')}/info/refs?service=git-upload-pack");
        request.Headers.Authorization = basic;
        request.Headers.UserAgent.ParseAdd("git/2.0 (lembos)");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var host = request.RequestUri!.Host;

        return response.StatusCode switch
        {
            HttpStatusCode.OK => new ProbeResult(
                VerificationStatus.Reachable, $"{host} accepted it for {address}."),

            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{host} refused it ({(int)response.StatusCode}). The token may be wrong, expired or revoked."),

            // A host that hides what a credential may not see answers 404 for it — so with a credential
            // presented, not found is as likely to mean "not allowed" as "not there".
            HttpStatusCode.NotFound when namedByBlueprint => new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{host} answered not found for {address} with this credential: it cannot see that repository, "
                + "or the repository no longer exists."),

            HttpStatusCode.NotFound => new ProbeResult(
                VerificationStatus.Unknown,
                $"{host} has no API Lembos knows how to ask about a token, and {address} is not a repository it "
                + "answers for, so there was nothing to present it at. It is checked again when a blueprint names a "
                + "repository under it and somebody asks."),

            _ => new ProbeResult(
                VerificationStatus.Misconfigured,
                $"{host} answered {(int)response.StatusCode} for {address}, which is not a git server's answer.")
        };
    }

    /// <summary>Whether a host speaks the registry protocol: <c>/v2/</c> answers or asks for a credential.</summary>
    internal static async Task<bool> IsRegistryAsync(HttpClient client, string host, CancellationToken ct)
    {
        using var response = await client.GetAsync($"https://{host}/v2/", ct);

        return response.StatusCode == HttpStatusCode.OK
            || (response.StatusCode == HttpStatusCode.Unauthorized && response.Headers.WwwAuthenticate.Count > 0);
    }

    /// <summary>
    /// The registry's own token handshake, asking for pull access to the path under the prefix. Given a host alone, it
    /// asks only for the token.
    /// </summary>
    internal static async Task<ProbeResult> ProbeRegistryAsync(
        HttpClient client,
        string address,
        AuthenticationHeaderValue basic,
        CancellationToken ct)
    {
        var parts = address.Split('/', 2);
        var host = parts[0];
        var repository = parts.Length > 1 ? parts[1] : null;

        using var challenge = await client.GetAsync($"https://{host}/v2/", ct);

        if (challenge.StatusCode == HttpStatusCode.OK)
        {
            return new ProbeResult(
                VerificationStatus.Reachable,
                $"{host} asks for no credential, so this one is accepted without being examined.");
        }

        var offered = challenge.Headers.WwwAuthenticate.FirstOrDefault();

        HttpRequestMessage request;

        if (offered is { Scheme: "Bearer", Parameter: { } parameters })
        {
            var fields = ParseChallenge(parameters);
            var realm = fields.GetValueOrDefault("realm")
                ?? throw new InvalidOperationException($"{host} offered a token without saying where to get one.");

            var query = new List<string>();
            if (fields.GetValueOrDefault("service") is { } service)
                query.Add($"service={Uri.EscapeDataString(service)}");
            if (repository is not null)
                query.Add($"scope={Uri.EscapeDataString($"repository:{repository}:pull")}");

            request = new HttpRequestMessage(
                HttpMethod.Get, query.Count == 0 ? realm : $"{realm}?{string.Join('&', query)}");
        }
        else
        {
            request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/");
        }

        using (request)
        {
            request.Headers.Authorization = basic;
            using var response = await client.SendAsync(request, ct);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => new ProbeResult(
                    VerificationStatus.Reachable, $"{host} accepted it for {address}."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{host} refused it ({(int)response.StatusCode}). The token may be wrong, expired or revoked."),
                _ => new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"{host} answered {(int)response.StatusCode} when asked for a token.")
            };
        }
    }

    /// <summary>
    /// Opens an SSH session with the key. Where a blueprint names a repository under the prefix, it then asks that
    /// repository for its reference listing over the same transport a fetch uses.
    /// </summary>
    /// <remarks>
    /// Two steps, because a refused key is the credential's fault and a repository the key cannot see is a grant that
    /// somebody has not made. A prefix that names an organisation can be checked only for the first.
    /// </remarks>
    private static ProbeResult ProbeSsh(string address, bool namedByBlueprint, SshArtifactCredential credential)
    {
        var url = ArtifactFetcher.GitUrl(address);
        var uri = new Uri(url);
        var user = string.IsNullOrEmpty(uri.UserInfo) ? null : uri.UserInfo.Split(':')[0];

        try
        {
            using (SshTransport.Connect(credential, uri.Host, uri.Port > 0 ? uri.Port : 22, user))
            {
            }
        }
        catch (InvalidOperationException error)
        {
            var text = error.Message;

            return new ProbeResult(
                text.Contains("authentication failed", StringComparison.OrdinalIgnoreCase)
                    ? VerificationStatus.Unauthorized
                    : text.Contains("Could not connect", StringComparison.Ordinal)
                        ? VerificationStatus.Unreachable
                        : VerificationStatus.Misconfigured,
                text);
        }

        if (!namedByBlueprint)
        {
            return new ProbeResult(
                VerificationStatus.Reachable,
                $"{uri.Host} accepted the key. No blueprint fetches from under this prefix yet, so no repository was "
                + "tried with it.");
        }

        try
        {
            ArtifactFetcher.EnsureIsolated();
            _ = SshTransport.Using(credential, presented: null, () => Repository.ListRemoteReferences(url).ToList());
            return new ProbeResult(VerificationStatus.Reachable, $"{uri.Host} accepted the key for {address}.");
        }
        catch (Exception error) when (error is LibGit2SharpException or InvalidOperationException)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{uri.Host} accepted the key, and it cannot read {address}: {error.Message}");
        }
    }

    /// <summary>The <c>key="value"</c> pairs of a <c>WWW-Authenticate</c> challenge.</summary>
    internal static Dictionary<string, string> ParseChallenge(string parameters) =>
        parameters
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim().Trim('"'), StringComparer.OrdinalIgnoreCase);
}
