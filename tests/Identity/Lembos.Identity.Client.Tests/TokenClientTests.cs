using System.Net;
using System.Security.Cryptography;

namespace Lembos.Identity.Client.Tests;

/// <summary>
/// What each grant sends to the token endpoint, and how the answer is read.
/// </summary>
[TestClass]
public class TokenClientTests
{
    public TestContext TestContext { get; set; } = null!;

    private static ClientCredential Machine(string clientId = "execution-agent")
    {
        using var rsa = RSA.Create(2048);
        return ClientCredential.Key(clientId, SigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem()));
    }

    // Why: the form is the whole protocol. A machine that sent its client id without the assertion type, or an
    // assertion addressed anywhere but the issuer it is calling, is refused as invalid_client either way.
    [TestMethod]
    public async Task AMachine_SendsAnAssertion_ToTheIssuersTokenEndpoint()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("token-1"));

        // When
        await identity.Client().RequestAsync(
            Machine(), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), TestContext.CancellationToken);

        // Then
        var sent = identity.Requests.Single();
        Assert.AreEqual(new Uri("https://identity.lembos.test/connect/token"), sent.Uri);
        Assert.AreEqual("client_credentials", sent.Form["grant_type"]);
        Assert.AreEqual("execution-agent", sent.Form["client_id"]);
        Assert.AreEqual("platform", sent.Form["scope"]);
        Assert.AreEqual(ClientAssertion.AssertionType, sent.Form["client_assertion_type"]);
        Assert.IsNull(sent.Form["client_secret"]);

        var claims = Jws.Claims(sent.Form["client_assertion"]!);
        Assert.AreEqual("https://identity.lembos.test", claims.GetProperty("aud").GetString());
        Assert.AreEqual("execution-agent", claims.GetProperty("sub").GetString());
    }

    // Why: the Portal is a web client and redeems its sessions' refresh tokens with its secret; no assertion is
    // involved, and a form that carried both would be refused for presenting two client authentications.
    [TestMethod]
    public async Task AWebClient_SendsItsSecret()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("token-1"));

        // When
        await identity.Client().RequestAsync(
            ClientCredential.Secret("portal", "s3cret"), TokenGrant.Refresh("refresh-1"), TestContext.CancellationToken);

        // Then
        var form = identity.Requests.Single().Form;
        Assert.AreEqual("refresh_token", form["grant_type"]);
        Assert.AreEqual("refresh-1", form["refresh_token"]);
        Assert.AreEqual("portal", form["client_id"]);
        Assert.AreEqual("s3cret", form["client_secret"]);
        Assert.IsNull(form["client_assertion"]);
        Assert.IsNull(form["scope"]);
    }

    // Why: the exchange is how a delegation-only account acts at all, and Identity reads the person from the
    // subject token by its declared type; without the type the request is malformed rather than refused.
    [TestMethod]
    public async Task AnExchange_NamesThePersonsToken()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("delegated"));

        // When
        await identity.Client().RequestAsync(
            Machine("agent-runner"),
            TokenGrant.Exchange("person-token", TokenGrant.PlatformScope),
            TestContext.CancellationToken);

        // Then
        var form = identity.Requests.Single().Form;
        Assert.AreEqual("urn:ietf:params:oauth:grant-type:token-exchange", form["grant_type"]);
        Assert.AreEqual("person-token", form["subject_token"]);
        Assert.AreEqual("urn:ietf:params:oauth:token-type:access_token", form["subject_token_type"]);
        Assert.AreEqual(ClientAssertion.AssertionType, form["client_assertion_type"]);
    }

    [TestMethod]
    public async Task AnIssuedToken_IsRead()
    {
        // Given
        var identity = new StandInIdentity(
            """{"access_token":"token-1","token_type":"Bearer","expires_in":300,"refresh_token":"refresh-2"}""");

        // When
        var response = await identity.Client().RequestAsync(
            ClientCredential.Secret("portal", "s3cret"), TokenGrant.Refresh("refresh-1"), TestContext.CancellationToken);

        // Then
        Assert.IsTrue(response.Issued);
        Assert.AreEqual("token-1", response.AccessToken);
        Assert.AreEqual("refresh-2", response.RefreshToken);
        Assert.AreEqual(TimeSpan.FromMinutes(5), response.ExpiresIn);
    }

    // Why: the OAuth error is the only thing that tells "this key is not the account's" from "no such client" from
    // "the account requires delegation" — the status reads the same for all three, so it is what a refusal says.
    [TestMethod]
    public async Task ARefusal_SaysTheOAuthError()
    {
        // Given
        var identity = new StandInIdentity(_ => StandInIdentity.Json(HttpStatusCode.BadRequest,
            """{"error":"invalid_client","error_description":"The specified client credentials are invalid."}"""));

        // When
        var response = await identity.Client().RequestAsync(
            Machine(), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), TestContext.CancellationToken);

        // Then
        Assert.IsFalse(response.Issued);
        Assert.AreEqual("invalid_client", response.Error);
        Assert.AreEqual("invalid_client — The specified client credentials are invalid.", response.Describe());
    }

    // Why: a proxy in front of Identity answers with its own page, and a refusal that read only JSON would report
    // "no detail" while the body held the reason.
    [TestMethod]
    public async Task ARefusalThatIsNotJson_SaysWhatCameBack()
    {
        // Given
        var identity = new StandInIdentity(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("upstream connect error")
        });

        // When
        var response = await identity.Client().RequestAsync(
            Machine(), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), TestContext.CancellationToken);

        // Then
        Assert.IsFalse(response.Issued);
        Assert.AreEqual("upstream connect error", response.Describe());
    }

    // Why: Identity budgets token requests per client and per address, and the wait it names is what lets a
    // pipeline say how long to back off rather than failing as though its key were wrong.
    [TestMethod]
    public async Task TooManyRequests_SaysWhenToTryAgain()
    {
        // Given
        var identity = new StandInIdentity(_ =>
        {
            var response = StandInIdentity.Json(HttpStatusCode.TooManyRequests, "{}");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(42));
            return response;
        });

        // When
        var response = await identity.Client().RequestAsync(
            Machine(), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), TestContext.CancellationToken);

        // Then
        Assert.AreEqual(HttpStatusCode.TooManyRequests, response.Status);
        Assert.AreEqual(TimeSpan.FromSeconds(42), response.RetryAfter);
    }

    // Why: a 200 without an access token is not a token, and a caller that checked only the status would send
    // its next call with an empty bearer.
    [TestMethod]
    public async Task ASuccessWithoutAToken_IsNotIssued()
    {
        var identity = new StandInIdentity("""{"token_type":"Bearer"}""");

        var response = await identity.Client().RequestAsync(
            Machine(), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), TestContext.CancellationToken);

        Assert.IsFalse(response.Issued);
        Assert.AreEqual("the answer carried no access_token", response.Describe());
    }
}
