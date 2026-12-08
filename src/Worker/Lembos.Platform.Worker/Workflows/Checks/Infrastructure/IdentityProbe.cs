using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Asks the system that issued a credential whether it still accepts it, and as whom, whatever the credential is used
/// for and whether anything uses it yet (ADR018).
/// </summary>
/// <remarks>
/// It asks the issuer the Orchestrator names, never one this worker chooses. Each issuer is asked the one question
/// every principal may ask, so a refusal is the credential's, never a policy that narrows what it may do.
/// </remarks>
internal sealed class IdentityProbe(IHttpClientFactory clients)
{
    public async Task<ProbeResult> ProbeAsync(
        IIssueCredentialForIdentityCheck_IssueCredentialForIdentityCheck_CredentialIdentityProbe probe,
        CancellationToken ct)
    {
        if (probe is IAnsweredIdentityProbeFields answered)
        {
            return new ProbeResult(
                Enum.TryParse<VerificationStatus>(answered.Status, out var status) ? status : VerificationStatus.Misconfigured,
                answered.Message, answered.AuthenticatedAs);
        }

        // What a step would be handed: an AWS session is asked of STS, a Cloudflare token of the account or the user that
        // owns it, a cluster's of the cluster.
        if (probe is ISessionIdentityProbeFields { Session: var issued })
        {
            return IssuedSession.From(issued) switch
            {
                AwsSession aws => await AwsTargetProbe.ProbeAsync(aws, accountId: null, ct),
                CloudflareSession cloudflare => await CloudflareApi.VerifyTokenAsync(
                    clients.CreateClient(SourceAccessProbe.HttpClientName), probe.Issuer, cloudflare.Token, ct),
                AzureAmbientSession ambient => await AzureAmbientProbe.ProbeAsync(ambient, ct),
                GcpAmbientSession ambient => await GcpAmbientProbe.ProbeAsync(
                    clients.CreateClient(SourceAccessProbe.HttpClientName), ambient, ct),
                var session => await KubernetesIdentityProbe.ProbeAsync(session, ct)
            };
        }

        if (probe is not IAccessIdentityProbeFields { Access: var access })
            return new ProbeResult(VerificationStatus.Misconfigured, "Nothing was issued to present.");

        try
        {
            // An SSH key is presented over SSH; a token is asked of its issuer's own API where this knows it, else over HTTPS.
            return (access, probe.CredentialType) switch
            {
                (ISshKeyAccessFields ssh, _) => await Task.Factory.StartNew(
                    () => ProbeSsh(probe.Issuer, ssh), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default),
                (ITokenAccessFields token, "GitLabToken") => await WhoAmIAsync(
                    $"{probe.Issuer}/api/v4/user", "GitLab", request => request.Headers.Add("PRIVATE-TOKEN", token.Token),
                    body => body.TryGetProperty("username", out var username) ? username.GetString() : null, ct),
                (ITokenAccessFields token, "OktaToken") => await WhoAmIAsync(
                    $"{probe.Issuer}/api/v1/users/me", "Okta",
                    request => request.Headers.Authorization = new AuthenticationHeaderValue("SSWS", token.Token),
                    body => body.TryGetProperty("profile", out var profile) && profile.TryGetProperty("login", out var login)
                        ? login.GetString()
                        : null,
                    ct),
                (ITokenAccessFields token, _) => await ProbeHttpsAsync(
                    new Uri(probe.Issuer), token.Username ?? "x-access-token", token.Token, ct),
                _ => new ProbeResult(
                    VerificationStatus.Misconfigured, $"This worker presents no {access.GetType().Name} to {probe.Issuer}.")
            };
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"{probe.Issuer} did not answer: {Probes.Innermost(error)}");
        }
    }

    private async Task<ProbeResult> ProbeHttpsAsync(Uri issuer, string username, string secret, CancellationToken ct)
    {
        var client = clients.CreateClient(SourceAccessProbe.HttpClientName);

        if (await GitHostApi.ProbeAsync(client, issuer.Host, [], secret, ct) is { } answered)
            return answered;

        if (await SourceAccessProbe.IsRegistryAsync(client, issuer.Host, ct))
        {
            var basic = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{secret}")));

            return await SourceAccessProbe.ProbeRegistryAsync(client, issuer.Host, basic, ct);
        }

        return new ProbeResult(
            VerificationStatus.Unknown,
            $"{issuer.Host} has no API Lembos knows how to ask about a token, and is not a registry. It is checked where "
            + "it is used, at the sources it opens.");
    }

    /// <summary>An SSH session authenticated with the key, against the host key the credential pins.</summary>
    private static ProbeResult ProbeSsh(string issuer, ISshKeyAccessFields access)
    {
        var (host, port) = issuer.LastIndexOf(':') is var colon and > 0 && int.TryParse(issuer[(colon + 1)..], out var given)
            ? (issuer[..colon], given)
            : (issuer, 22);

        var user = access.User;
        var credential = new SshArtifactCredential(user, access.PrivateKey, access.Passphrase, access.HostKeyFingerprint);

        try
        {
            using (SshTransport.Connect(credential, host, port, user))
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

        return new ProbeResult(VerificationStatus.Reachable, $"{host} accepted the key for {user}.", $"{user}@{host}");
    }

    /// <summary>A service's own "who am I": accepted, and the name it gives, or refused.</summary>
    private async Task<ProbeResult> WhoAmIAsync(
        string url,
        string service,
        Action<HttpRequestMessage> authenticate,
        Func<JsonElement, string?> name,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        authenticate(request);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("lembos");

        using var response = await clients.CreateClient(SourceAccessProbe.HttpClientName).SendAsync(request, ct);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{service} refused the token ({(int)response.StatusCode}). It may be wrong, expired or revoked.");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new ProbeResult(
                VerificationStatus.Misconfigured,
                $"{url} answered {(int)response.StatusCode}, which is not {service}'s answer. Is the URL its instance?");
        }

        string? who;

        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            who = name(body.RootElement);
        }
        catch (JsonException)
        {
            who = null;
        }

        return new ProbeResult(
            VerificationStatus.Reachable, $"{service} accepted the token{(who is null ? "" : $" as {who}")}.", who);
    }
}
