using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// The account-provisioning surface, and what it refuses.
/// </summary>
/// <remarks>
/// This is the one endpoint group in the principals work that <em>adds</em> a capability rather than
/// removing one — a way to create sign-in accounts over HTTP. The refusals are therefore the point, and
/// they are written first-class rather than as an afterthought to the happy path.
/// </remarks>
[TestClass]
public class AdminEndpointTests
{
    public TestContext TestContext { get; set; } = null!;

    private async Task<string> TokenForAsync(string clientId)
    {
        var response = await LembosApp.MachineTokenAsync(clientId, TestContext.CancellationToken);

        Assert.IsTrue(response.Issued, response.Body);

        return response.AccessToken!;
    }

    private async Task<HttpResponseMessage> ProvisionAsync(
        string? token,
        string externalId,
        string email,
        HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/accounts")
        {
            Content = JsonContent.Create(new
            {
                Provider = "GitHub",
                ExternalId = externalId,
                Email = email,
                DisplayName = "Directory Member"
            })
        };

        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return await (client ?? LembosApp.IdentityInternalListenerClient).SendAsync(request, TestContext.CancellationToken);
    }

    // Why: this is what turns the listener split from a deployment convention into a property. The routes
    // are gated on Connection.LocalPort — the socket the request arrived on — rather than on RequireHost,
    // because the Host header is written by the caller and a forged one would sail past it.
    //
    // 404 rather than 403: on the public listener this surface should not appear to exist.
    [TestMethod]
    public async Task TheAdminSurfaceIsNotReachableOnThePublicListener()
    {
        var token = await TokenForAsync("directory-synchronizer");

        var response = await ProvisionAsync(
            token, "public-listener", "public-listener@example.com", LembosApp.Client);

        var diagnostic = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode,
            $"The account-provisioning surface answered on the public endpoint. Body: {diagnostic}");
    }

    // Why: 401 and not 302. This host's default scheme is the Blazor application cookie, so a policy that
    // did not name the validation scheme explicitly would redirect a token-bearing caller to the login page
    // — turning "you may not do this" into a login form, which a machine cannot read and a reviewer would
    // mistake for the endpoint being unreachable.
    [TestMethod]
    public async Task ProvisioningWithoutATokenIsRefusedAsUnauthorized()
    {
        var response = await ProvisionAsync(token: null, "no-token", "no-token@example.com");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Why: THE test for this surface. drift-reconciler is a perfectly valid, fully authenticated service
    // account — it simply does not hold identity:accounts:manage. If authentication alone were enough, every
    // machine on the platform could mint sign-in accounts.
    [TestMethod]
    public async Task AValidTokenWithoutThePermissionIsRefused()
    {
        var token = await TokenForAsync("drift-reconciler");

        var response = await ProvisionAsync(token, "under-privileged", "under-privileged@example.com");
        var diagnostic = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, diagnostic);
    }

    // Why: the Directory Synchronizer is the one principal that may do this, and it must actually work — a
    // guard that refuses everyone is not a guard, it is an outage.
    [TestMethod]
    public async Task TheSynchronizerCanProvisionAnAccount()
    {
        var token = await TokenForAsync("directory-synchronizer");
        var externalId = $"gh-{Guid.CreateVersion7():N}";

        var response = await ProvisionAsync(token, externalId, $"{externalId}@example.com");
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        var challenge = response.Headers.TryGetValues("WWW-Authenticate", out var values)
            ? string.Join(" | ", values)
            : "(none)";

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
            $"challenge={challenge} body={body} uri={response.RequestMessage?.RequestUri}");

        var document = JsonDocument.Parse(body).RootElement;
        Assert.IsTrue(document.GetProperty("created").GetBoolean());
        Assert.AreNotEqual(Guid.Empty, document.GetProperty("id").GetGuid());
    }

    // Why: a sign-in refused for having no account says whether the directory is being read, and only the sync can
    // say so; the route has to accept the synchronizer and be invisible to everyone else, as its neighbours are.
    [TestMethod]
    public async Task TheSynchronizerCanSayHowTheDirectoryReadWent_AndNobodyElseCan()
    {
        async Task<HttpStatusCode> ReportAsync(string? token, HttpClient client)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/admin/accounts/directory")
            {
                Content = JsonContent.Create(new { Provider = "GitHub", Healthy = false, Message = "401 from GitHub" })
            };

            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(request, TestContext.CancellationToken);
            return response.StatusCode;
        }

        var synchronizer = await TokenForAsync("directory-synchronizer");

        Assert.AreEqual(HttpStatusCode.NoContent, await ReportAsync(synchronizer, LembosApp.IdentityInternalListenerClient));
        Assert.AreEqual(HttpStatusCode.Unauthorized, await ReportAsync(null, LembosApp.IdentityInternalListenerClient));
        Assert.AreEqual(HttpStatusCode.NotFound, await ReportAsync(synchronizer, LembosApp.Client));
    }

    // Why: the sync runs on a schedule and Temporal delivers activities at least once, so provisioning the
    // same member twice is the normal case rather than an edge one. Matching is by the external login row
    // ASP.NET Identity already keeps, which is also why someone who self-registered before this existed is
    // adopted rather than duplicated.
    [TestMethod]
    public async Task ProvisioningTheSameMemberTwiceReturnsTheSameAccount()
    {
        var token = await TokenForAsync("directory-synchronizer");
        var externalId = $"gh-{Guid.CreateVersion7():N}";
        var email = $"{externalId}@example.com";

        var first = await ProvisionAsync(token, externalId, email);
        var second = await ProvisionAsync(token, externalId, email);

        var firstBody = JsonDocument.Parse(
            await first.Content.ReadAsStringAsync(TestContext.CancellationToken)).RootElement;
        var secondBody = JsonDocument.Parse(
            await second.Content.ReadAsStringAsync(TestContext.CancellationToken)).RootElement;

        Assert.AreEqual(HttpStatusCode.OK, second.StatusCode);
        Assert.AreEqual(firstBody.GetProperty("id").GetGuid(), secondBody.GetProperty("id").GetGuid());

        Assert.IsTrue(firstBody.GetProperty("created").GetBoolean());
        Assert.IsFalse(secondBody.GetProperty("created").GetBoolean(),
            "The second call created a second account for one directory member.");
    }
}
