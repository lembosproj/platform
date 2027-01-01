using System.Net;
using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Identity.Client;

namespace Lembos.IntegrationTests;

/// <summary>
/// Who the Orchestrator's windows apply to, and the per-address budgets in front of the Orchestrator and the Portal.
/// </summary>
[TestClass]
public class RateLimitTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: whether a caller is the Portal is read off the client the introspected token names, and nothing short of a
    // real Identity says whether introspection carries it. If it did not, every person in the Portal would be a third
    // party, and the Portal would start refusing its own pages at the first busy minute.
    [TestMethod]
    public async Task APersonThroughThePortalsClientIsNotLimited()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);

        await AssertNotLimitedAsync(token);
    }

    // Why: the agent runner's token is the person's, delegated, and what says an agent is asking is the client the
    // introspected token names, which only a real exchange shows. Read as the Portal's, or as the platform's own, an
    // agent would have no limit.
    [TestMethod]
    public async Task TheAgentRunnerActingForAPersonIsLimited()
    {
        // The grant first, then the subject token: what permits the exchange travels on the subject token.
        await PlatformCalls.SetConsentAsync(
            GlobalAdminUser.Id, BuiltInServiceAccounts.AgentRunner.ClientId, granted: true, TestContext.CancellationToken);

        var exchanged = await LembosApp.Tokens.RequestAsync(
            LembosApp.Machine(BuiltInServiceAccounts.AgentRunner.ClientId),
            TokenGrant.Exchange(await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken), TokenGrant.PlatformScope),
            TestContext.CancellationToken);

        Assert.IsTrue(exchanged.Issued, exchanged.Body);

        var response = await PlatformCalls.RefusedGraphQlAsync(
            exchanged.AccessToken!, MoreChangesThanAWindow(), new { }, HttpStatusCode.TooManyRequests,
            TestContext.CancellationToken);

        Assert.Contains("RATE_LIMITED", PlatformCalls.ErrorCodesOf(response), response.ToString());
    }

    // Why: a token is introspected at Identity on its first use, and Identity leaves introspection unmetered because
    // the Orchestrator is its only caller. An address that keeps failing to authenticate is turned away here before
    // its next token is sent there.
    //
    // From an address of its own, at the listener, so the budget this spends is nobody else's (see
    // LembosApp.IdentityListenerClient).
    [TestMethod]
    public async Task AnAddressThatKeepsFailingToAuthenticate_IsRefusedByTheOrchestrator()
    {
        // The default window is 60 a minute.
        const int attempts = 70;
        HttpResponseMessage? refused = null;

        for (var attempt = 0; attempt < attempts && refused is null; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql");
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { query = "{ __typename }" }), Encoding.UTF8, "application/json");
            request.Headers.Add("X-Forwarded-For", "203.0.113.41");

            var response = await LembosApp.OrchestratorListenerClient.SendAsync(request, TestContext.CancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                refused = response;
                continue;
            }

            Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode, $"Attempt {attempt}.");
            response.Dispose();
        }

        Assert.IsNotNull(refused, $"{attempts} unauthenticated requests from one address were all answered.");

        using (refused)
        {
            var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(TestContext.CancellationToken));

            Assert.IsNotNull(refused.Headers.RetryAfter, "A 429 should say when to try again.");
            Assert.AreEqual(
                "RATE_LIMITED",
                body.RootElement.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
        }
    }

    // Why: the callback a sign-in comes back to redeems a code at Identity's token endpoint, and the circuit a tab
    // opens holds state in the pod. A browser can loop over both, so both are bounded per address; this asks the
    // first door of a sign-in.
    [TestMethod]
    public async Task SigningInInALoopFromOneAddress_IsRefusedByThePortal()
    {
        // The default window is 60 a minute.
        const int attempts = 70;
        HttpStatusCode? limited = null;

        for (var attempt = 0; attempt < attempts && limited is null; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/account/login");
            request.Headers.Add("X-Forwarded-For", "203.0.113.42");
            request.Headers.Add("X-Forwarded-Proto", "https");

            using var response = await LembosApp.PortalListenerClient.SendAsync(request, TestContext.CancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                limited = response.StatusCode;
                Assert.IsNotNull(response.Headers.RetryAfter, "A 429 should say when to try again.");
                continue;
            }

            // Until the window is spent, each is sent on to Identity to sign in.
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"Attempt {attempt}.");
        }

        Assert.IsNotNull(limited, $"{attempts} sign-ins from one address were all sent on to Identity.");
    }

    /// <summary>
    /// Sends one document aliasing more changes than a third party's whole window holds — 120 by default — which a
    /// third party is refused outright and the platform is not.
    /// </summary>
    /// <remarks>
    /// Each change archives a component that does not exist, so every one is refused as not found and nothing is
    /// written; a not-found also proves the changes ran rather than being refused before they were charged.
    /// </remarks>
    private async Task AssertNotLimitedAsync(string token)
    {
        var response = await PlatformCalls.GraphQlAsync(
            token, MoreChangesThanAWindow(), new { }, TestContext.CancellationToken);

        // A spent window comes back as a GraphQL error. The not-found comes back in each change's payload.
        Assert.DoesNotContain("RATE_LIMITED", PlatformCalls.ErrorCodesOf(response), PlatformCalls.ErrorMessagesOf(response));
        Assert.Contains("NotFoundError", PlatformCalls.PayloadErrorsOf(response), PlatformCalls.ErrorMessagesOf(response));
    }

    private static string MoreChangesThanAWindow()
    {
        var missing = Guid.CreateVersion7();
        var changes = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 121).Select(change =>
                $"change{change}: archiveComponent(input: {{ id: \"{missing}\" }}) {{ component {{ id }} errors {{ __typename }} }}"));

        return $"mutation {{ {changes} }}";
    }
}
