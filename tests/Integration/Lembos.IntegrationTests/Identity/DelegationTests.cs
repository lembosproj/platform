using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Identity.Client;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// Whether a machine may act for a person, and with what authority when it does.
/// </summary>
/// <remarks>
/// Two rules, and delegation is only correct if both hold.
/// <list type="number">
/// <item><description>
/// <b>The person has to have agreed.</b> RFC 8693 puts that on the subject token as <c>may_act</c>, and until
/// that was built nothing wrote it — so no exchange could be performed at all. What OpenIddict
/// itself enforces turned out to be adjacent: a subject token carrying audiences is refused unless one of them
/// names the requesting client (<c>ID2187</c>), which is why the grant writes both.
/// </description></item>
/// <item><description>
/// <b>The authority is the intersection, never a substitution.</b> The seeded admin holds Administrator (every
/// permission) and <c>agent-runner</c> holds Contributor, so a correct implementation narrows to Contributor's
/// set and a broken one hands back everything.
/// </description></item>
/// </list>
/// </remarks>
[TestClass]
public class DelegationTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string AgentClientId = "agent-runner";
    private const string Secret = "integration-tests-only";

    /// <summary>The administrator's authorisation of the agent, as their consent would have recorded it.</summary>
    private Task SetGrantAsync(bool granted) =>
        PlatformCalls.SetConsentAsync(
            GlobalAdminUser.Id, AgentClientId, granted, TestContext.CancellationToken);

    private Task<TokenResponse> ExchangeAsync(string subjectToken) =>
        LembosApp.Tokens.RequestAsync(
            LembosApp.Machine(AgentClientId),
            TokenGrant.Exchange(subjectToken, TokenGrant.PlatformScope),
            TestContext.CancellationToken);

    /// <summary>
    /// A subject token for a person.
    /// </summary>
    /// <remarks>
    /// Through the shared helper, which pins the same password the fixture seeds the account with. Spelled as
    /// a literal here once, it silently stopped matching the generated parameter and every test in this file
    /// failed at sign-in — reported as an invalid password, which reads as a broken grant rather than as a
    /// fixture that never set the value it was posting.
    /// </remarks>
    private Task<string> GetUserTokenAsync() =>
        PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);

    /// <summary>Asks the server what a token actually grants, which is what the Orchestrator does.</summary>
    private async Task<JsonElement> IntrospectAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token })
        };

        // The Orchestrator is the registered introspection client, so it is the one used here.
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String("orchestrator:integration-tests-only"u8.ToArray()));

        var response = await LembosApp.Client.SendAsync(request, TestContext.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static HashSet<string> PermissionsOf(JsonElement document) =>
        document.TryGetProperty("permission", out var permission)
            ? permission.ValueKind is JsonValueKind.Array
                ? [.. permission.EnumerateArray().Select(value => value.GetString()!)]
                : [permission.GetString()!]
            : [];

    // Why: THE test for this design. The Orchestrator authorizes on the introspection response, not on the
    // token — so an enricher that re-derives permissions from the subject alone would silently hand back the
    // administrator's full set for a token deliberately issued with less. That failure is invisible from the
    // token itself, which is why the assertion is made here and not on the exchange response.
    [TestMethod]
    public async Task DelegatedAuthorityIsTheIntersection_NotTheUsersOwn()
    {
        // The grant first, and then the token: what permits the exchange travels *on* the subject token, so a
        // token minted before the authorisation existed cannot be used with it.
        await SetGrantAsync(granted: true);

        var userToken = await GetUserTokenAsync();

        var direct = PermissionsOf(await IntrospectAsync(userToken));
        Assert.IsNotEmpty(direct, "The administrator should hold permissions directly.");

        var exchanged = await ExchangeAsync(userToken);

        Assert.IsTrue(exchanged.Issued, exchanged.Body);

        var delegated = PermissionsOf(await IntrospectAsync(exchanged.AccessToken!));

        Assert.IsTrue(
            delegated.IsProperSubsetOf(direct),
            $"Delegated authority must be strictly narrower than the user's own. "
            + $"User held {direct.Count}, delegated reported {delegated.Count}.");
    }

    // Why: the grant has to be a gate rather than a formality. A machine that can exchange any person's token
    // for a delegated one is an impersonation feature with extra steps, so the refusal is the property worth
    // asserting — and it is asserted after a withdrawal, which is the state an operator can actually produce.
    [TestMethod]
    public async Task AnUnauthorisedAgentCannotExchangeAPersonsToken()
    {
        await SetGrantAsync(granted: false);

        var userToken = await GetUserTokenAsync();
        var refused = await ExchangeAsync(userToken);

        Assert.IsFalse(
            refused.Issued,
            "An agent the person has not authorised was handed a delegated token: " + refused.Body);

        Assert.AreEqual("invalid_grant", refused.Error, refused.Body);
    }

    // Why: a withdrawal has to reach the next token, or "revoke" means nothing an operator can rely on. The
    // grant is written into the token at issue time, so this is the assertion that a re-issued token stops
    // carrying it — the part revocation can actually control.
    [TestMethod]
    public async Task AWithdrawnAuthorisationStopsTheNextExchange()
    {
        await SetGrantAsync(granted: true);
        var permitted = await ExchangeAsync(await GetUserTokenAsync());
        Assert.IsTrue(permitted.Issued, permitted.Body);

        await SetGrantAsync(granted: false);
        var refused = await ExchangeAsync(await GetUserTokenAsync());

        Assert.IsFalse(refused.Issued,
            "A token issued after the authorisation was withdrawn is still exchangeable: " + refused.Body);
    }
}
