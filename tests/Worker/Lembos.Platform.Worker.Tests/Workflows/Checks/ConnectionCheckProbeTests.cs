using System.Net;
using System.Net.Http.Headers;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// The probes turn a host's answer into what the platform records. Getting the mapping wrong is silent: a
/// refused token recorded as "not found" sends somebody looking for a deleted repository.
/// </summary>
[TestClass]
public class ConnectionCheckProbeTests
{
    // ── Fetching an artifact ──

    [TestMethod]
    [DataRow("remote authentication required but no callback set", BlueprintVersionAvailability.Unauthorized)]
    [DataRow("too many redirects or authentication replays", BlueprintVersionAvailability.Unauthorized)]
    [DataRow("unexpected http status code: 404", BlueprintVersionAvailability.NotFound)]
    [DataRow("failed to resolve address for github.invalid: nodename nor servname provided", BlueprintVersionAvailability.Unreachable)]
    [DataRow("something nobody anticipated", BlueprintVersionAvailability.Error)]
    public void ATransportFailure_IsSortedIntoWhatWasFound(string message, BlueprintVersionAvailability expected)
    {
        var result = ArtifactProbe.Classify(message, "https://github.com/acme/infra", credential: null);

        Assert.AreEqual(expected, result.Status);
    }

    // Why: a host that hides private repositories asks an anonymous fetch for credentials whether or not the
    // repository exists, so the message has to offer the fix for the likelier case.
    [TestMethod]
    public void AnAnonymousRefusal_SaysARegisteredCredentialWouldOpenIt()
    {
        var result = ArtifactProbe.Classify(
            "remote authentication required but no callback set", "https://github.com/acme/infra", credential: null);

        Assert.Contains("give a credential", result.Message!);
    }

    // ── Presenting a credential ──

    private sealed class Host(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static Task<ProbeResult> PresentAsync(
        Host host, string type, string address, bool namedByBlueprint = true, params string[] prefixes) =>
        new SourceAccessProbe(new Clients(host))
            .ProbeAsync(type, prefixes.Length == 0 ? [address] : prefixes, address, namedByBlueprint,
                "x-access-token", "token", CancellationToken.None);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static bool IsApi(HttpRequestMessage request) =>
        request.RequestUri!.Host.StartsWith("api.", StringComparison.Ordinal)
        || request.RequestUri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal);

    // Why: a fetch sends credentials only when asked, and a public repository never asks — so where a host has no
    // API to ask, the check has to send them with the first request, or a wrong token would pass.
    [TestMethod]
    public async Task OnAHostWithNoApi_AGitCredential_IsPresentedWithTheFirstRequest()
    {
        var host = new Host(request => IsApi(request)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK));

        var result = await PresentAsync(host, "Git", "https://git.example.org/acme/infra");

        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        var request = host.Requests.Last();
        Assert.AreEqual("https://git.example.org/acme/infra/info/refs?service=git-upload-pack", request.RequestUri!.ToString());
        Assert.AreEqual("Basic", request.Headers.Authorization!.Scheme);
    }

    // Why: an organisation is not a repository anything can be fetched from, and a credential is checked the moment
    // it says what it opens — so GitHub's own API is asked whether it takes the token, and whether the token can see
    // what each prefix names, with no blueprint needed.
    [TestMethod]
    public async Task OnGitHub_TheApiIsAsked_AboutTheTokenAndEveryPrefix()
    {
        var host = new Host(request => request.RequestUri!.AbsolutePath switch
        {
            "/user" => Json("""{"login": "acme-bot"}"""),
            "/users/acme" or "/repos/acme-labs/charts" => Json("{}"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await PresentAsync(
            host, "Git", "https://github.com/acme", namedByBlueprint: false,
            "https://github.com/acme", "https://github.com/acme-labs/charts");

        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("as acme-bot", result.Message);
        Assert.IsTrue(host.Requests.All(request => request.RequestUri!.Host == "api.github.com"));
        Assert.IsTrue(host.Requests.All(request => request.Headers.Authorization!.Scheme == "Bearer"));
    }

    [TestMethod]
    public async Task OnGitHub_ATokenTheApiRefuses_IsUnauthorized()
    {
        var host = new Host(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await PresentAsync(host, "Git", "https://github.com/acme", namedByBlueprint: false);

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("refused the token", result.Message);
    }

    // Why: a token GitLab takes may still not reach a group — the grant somebody has not made — and the answer has to
    // say which, since a credential's prefixes are what decide where it is sent.
    [TestMethod]
    public async Task OnGitLab_APrefixTheTokenCannotSee_IsNamed()
    {
        var host = new Host(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v4/user" => Json("""{"username": "group_7_bot"}"""),
            "/api/v4/namespaces/acme%2Fplatform" => Json("{}"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var result = await PresentAsync(
            host, "Git", "https://git.example.org/acme/platform", namedByBlueprint: false,
            "https://git.example.org/acme/platform", "https://git.example.org/acme/secret");

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("cannot see acme/secret", result.Message);
        Assert.DoesNotContain("acme/platform,", result.Message);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized, true, VerificationStatus.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden, true, VerificationStatus.Unauthorized)]
    [DataRow(HttpStatusCode.NotFound, true, VerificationStatus.Unauthorized)]
    [DataRow(HttpStatusCode.NotFound, false, VerificationStatus.Unknown)]
    [DataRow(HttpStatusCode.InternalServerError, true, VerificationStatus.Misconfigured)]
    public async Task AGitHostsAnswer_IsRecordedAsWhatItMeans(
        HttpStatusCode answer, bool namedByBlueprint, VerificationStatus expected)
    {
        var host = new Host(request => IsApi(request) ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(answer));

        var result = await PresentAsync(host, "Git", "https://git.example.org/acme/infra", namedByBlueprint);

        Assert.AreEqual(expected, result.Status);
    }

    [TestMethod]
    public async Task AnOciCredential_IsTradedForATokenWhereTheRegistrySays()
    {
        // Given — the registry's own handshake: refuse, and say where tokens are issued.
        var host = new Host(request => request.RequestUri!.AbsolutePath == "/v2/"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers =
                {
                    WwwAuthenticate =
                    {
                        new AuthenticationHeaderValue("Bearer", "realm=\"https://ghcr.io/token\",service=\"ghcr.io\"")
                    }
                }
            }
            : new HttpResponseMessage(HttpStatusCode.OK));

        // When
        var result = await PresentAsync(host, "Oci", "ghcr.io/acme/postgres");

        // Then
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        var token = host.Requests[1];
        Assert.AreEqual("ghcr.io", token.RequestUri!.Host);
        Assert.Contains("scope=repository%3Aacme%2Fpostgres%3Apull", token.RequestUri.Query);
        Assert.IsNotNull(token.Headers.Authorization);
    }

    [TestMethod]
    public async Task AnOciCredentialTheTokenServiceRefuses_IsUnauthorized()
    {
        var host = new Host(request => request.RequestUri!.AbsolutePath == "/v2/"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers = { WwwAuthenticate = { new AuthenticationHeaderValue("Bearer", "realm=\"https://ghcr.io/token\"") } }
            }
            : new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await PresentAsync(host, "Oci", "ghcr.io/acme/postgres");

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
    }

    [TestMethod]
    public async Task AHostThatDoesNotAnswer_IsUnreachable()
    {
        var host = new Host(_ => throw new HttpRequestException("connection refused"));

        var result = await PresentAsync(host, "Git", "https://git.invalid/acme/infra");

        Assert.AreEqual(VerificationStatus.Unreachable, result.Status);
    }

    // ── What a fetch is given ──

    // Why: git writes one SSH address two ways, and libgit2 is only given the registered ssh:// form — the short
    // form would otherwise reach a transport libgit2 does not have.
    [TestMethod]
    [DataRow("git@github.com:acme/infra.git", "ssh://git@github.com/acme/infra.git")]
    [DataRow("ssh://git@github.com/acme/infra.git", "ssh://git@github.com/acme/infra.git")]
    [DataRow("https://github.com/acme/infra.git", "https://github.com/acme/infra.git")]
    public void AnAddress_IsGivenToLibgit2AsAUrl(string location, string expected)
    {
        Assert.AreEqual(expected, ArtifactFetcher.GitUrl(location));
    }
}
