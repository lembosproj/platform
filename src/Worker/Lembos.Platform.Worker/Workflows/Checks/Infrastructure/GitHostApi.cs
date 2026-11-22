using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Core.Infrastructure;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Asks a git host's own API whether a token is accepted, and whether it can see each prefix a credential opens. So a
/// credential is checked without a repository to fetch, whether or not a blueprint uses it yet (ADR018).
/// </summary>
/// <remarks>Knows GitHub (github.com, or Enterprise Server at <c>/api/v3</c>) and GitLab at <c>/api/v4</c>.</remarks>
internal static class GitHostApi
{
    private sealed record Api(string Name, string BaseUrl, bool IsGitLab);

    /// <summary>What the host's API says, or null when the host has no API this knows how to ask.</summary>
    public static async Task<ProbeResult?> ProbeAsync(
        HttpClient client,
        string host,
        IReadOnlyList<string> urlPrefixes,
        string token,
        CancellationToken ct)
    {
        // A token opens one host, so only the prefixes written for this one are asked about.
        var paths = urlPrefixes.Select(prefix => PathOf(prefix, host)).OfType<string>().Where(path => path.Length > 0).ToList();

        Api[] candidates = string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            ? [new Api("GitHub", "https://api.github.com", IsGitLab: false)]
            : [new Api("GitLab", $"https://{host}/api/v4", IsGitLab: true), new Api("GitHub", $"https://{host}/api/v3", IsGitLab: false)];

        foreach (var api in candidates)
        {
            using var who = await SendAsync(client, $"{api.BaseUrl}/user", token, ct);

            if (who.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{api.Name} at {host} refused the token. It may be wrong, expired or revoked.");
            }

            // Forbidden is a token that is valid and not allowed to say who it is — a narrowly scoped one.
            if (who.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Forbidden))
                continue;

            var login = who.StatusCode == HttpStatusCode.OK ? await LoginOf(who, ct) : null;
            var accepted = $"{api.Name} accepted the token{(login is null ? "" : $" as {login}")}";

            var unseen = new List<string>();
            foreach (var path in paths)
            {
                if (!await SeesAsync(client, api, path, token, ct))
                    unseen.Add(path);
            }

            if (paths.Count == 0)
                return new ProbeResult(VerificationStatus.Reachable, $"{accepted}.", login);

            return unseen.Count == 0
                ? new ProbeResult(VerificationStatus.Reachable, $"{accepted}, and it can see {string.Join(", ", paths)}.", login)
                : new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{accepted}, and it cannot see {string.Join(", ", unseen)}: it has no access there, or the path "
                    + "is wrong.");
        }

        return null;
    }

    /// <summary>Whether the token can see a repository, or the organisation, group or user that holds them.</summary>
    /// <remarks>
    /// On GitHub a path with two segments is a repository, and one segment is an owner. On GitLab, where groups nest, a
    /// path is tried as a project and then as a namespace. Both hosts answer not found for what a token may not see.
    /// </remarks>
    private static async Task<bool> SeesAsync(HttpClient client, Api api, string path, string token, CancellationToken ct)
    {
        string[] candidates = api.IsGitLab
            ? [$"projects/{Uri.EscapeDataString(path)}", $"namespaces/{Uri.EscapeDataString(path)}"]
            : path.Split('/') is [var owner, var repository, ..]
                ? [$"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repository)}"]
                : [$"users/{Uri.EscapeDataString(path)}"];

        foreach (var candidate in candidates)
        {
            using var response = await SendAsync(client, $"{api.BaseUrl}/{candidate}", token, ct);

            if (response.StatusCode == HttpStatusCode.OK)
                return true;
        }

        return false;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("lembos");

        return await client.SendAsync(request, ct);
    }

    /// <summary>The account the token is: GitHub calls it the login, GitLab the username.</summary>
    private static async Task<string?> LoginOf(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

            return body.RootElement.TryGetProperty("login", out var login) ? login.GetString()
                : body.RootElement.TryGetProperty("username", out var username) ? username.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The path a prefix names on <paramref name="host"/>; null for another host's prefix.</summary>
    private static string? PathOf(string prefix, string host) =>
        Uri.TryCreate(prefix, UriKind.Absolute, out var uri) && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)
            ? uri.AbsolutePath.Trim('/')
            : null;
}
