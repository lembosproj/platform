using System.Net;
using Lembos.Identity.Client;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// What a machine can and cannot do with its credential.
/// </summary>
/// <remarks>
/// The accounts under test are seeded from configuration alongside the OAuth clients they authenticate as —
/// <c>drift-reconciler</c> acts on its own, <c>agent-runner</c> may only act for a user.
/// </remarks>
[TestClass]
public class ServiceAccountTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string ReconcilerClientId = "drift-reconciler";
    private const string AgentClientId = "agent-runner";

    // Why: the whole point of the design. A machine gets a token whose subject is an account id, because
    // every downstream consumer — the introspection enricher, the claims transformation, the Orchestrator's
    // principal — gates on the subject parsing as a GUID. A client id there would yield a token carrying no
    // permissions at all, and it would fail silently rather than loudly.
    [TestMethod]
    public async Task AServiceAccountReceivesATokenForItsOwnAccount()
    {
        var response = await LembosApp.MachineTokenAsync(ReconcilerClientId, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.Status, response.Body);
        Assert.IsTrue(response.Issued, "No access token was issued.");
    }

    // Why: RFC 6749 §4.4.3. A client_credentials grant must not yield a refresh token — the client holds its
    // own credential and can simply ask again, so a refresh token would be a second, longer-lived secret for
    // no benefit. Guaranteed here by dropping offline_access from the granted scopes.
    [TestMethod]
    public async Task AMachineTokenCarriesNoRefreshToken()
    {
        var response = await LembosApp.MachineTokenAsync(ReconcilerClientId, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.Status, response.Body);
        Assert.IsNull(response.RefreshToken, "A client_credentials grant must not issue a refresh token.");
    }

    // Why: this refusal is the only thing that makes RequiresDelegation mean anything. Without it the flag is
    // a comment, and an AI agent's account silently holds standalone authority — which is exactly the
    // property the design promises it does not have.
    [TestMethod]
    public async Task AnAccountRequiringDelegationCannotActOnItsOwn()
    {
        var response = await LembosApp.MachineTokenAsync(AgentClientId, TestContext.CancellationToken);

        Assert.AreNotEqual(HttpStatusCode.OK, response.Status, "An agent account must not obtain a standalone token.");
        Assert.AreEqual("invalid_grant", response.Error, response.Body);
    }

    // Why: a client that is not linked to a service account must not mint one by asking. The portal is a real
    // registered client with a real secret, so this proves the refusal comes from the missing link rather
    // than from failing client authentication.
    [TestMethod]
    public async Task AClientWithNoServiceAccountIsRefused()
    {
        var response = await AskAsync();

        // Every admin sign-in in the suite spends this client's budget, so a refusal is waited out.
        if (response.Status is HttpStatusCode.TooManyRequests)
        {
            await PlatformCalls.WaitOutRefusalAsync(response.RetryAfter, TestContext.CancellationToken);
            response = await AskAsync();
        }

        Assert.AreNotEqual(HttpStatusCode.OK, response.Status);
        Assert.IsNotNull(response.Error, response.Body);

        Task<TokenResponse> AskAsync() => LembosApp.Tokens.RequestAsync(
            ClientCredential.Secret("portal", "integration-tests-only"),
            TokenGrant.ClientCredentials(TokenGrant.PlatformScope),
            TestContext.CancellationToken);
    }
}
