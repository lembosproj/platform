using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Client.Tests;

/// <summary>
/// When a service account's token is reused, when it is asked for again, and what a call carries.
/// </summary>
[TestClass]
public class ServiceAccountTokenSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    private static ServiceAccountTokenSource Source(StandInIdentity identity, StoppedClock? clock = null)
    {
        using var rsa = RSA.Create(2048);

        return new ServiceAccountTokenSource(
            ClientCredential.Key("drift-reconciler", SigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem())),
            [TokenGrant.PlatformScope],
            () => identity.Client(clock),
            NullLogger<ServiceAccountTokenSource>.Instance,
            clock);
    }

    // Why: the token endpoint budgets requests per client id. A source that asked on every call would spend a
    // whole account's budget on one busy module, and one that never renewed would send a lapsed token and pay a
    // refused call for every renewal.
    [TestMethod]
    public async Task AToken_IsReusedUntilFourFifthsOfItsLifetimeHavePassed()
    {
        // Given
        var clock = new StoppedClock();
        var identity = new StandInIdentity(StandInIdentity.Token("first"), StandInIdentity.Token("second"));
        var source = Source(identity, clock);

        // When
        var first = await source.GetTokenAsync(TestContext.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(239));
        var stillFirst = await source.GetTokenAsync(TestContext.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await source.GetTokenAsync(TestContext.CancellationToken);

        // Then
        Assert.AreEqual("first", first);
        Assert.AreEqual("first", stillFirst);
        Assert.AreEqual("second", second);
        Assert.HasCount(2, identity.Requests);
    }

    // Why: with no lifetime to renew by, any guess either renews too often or hands out a dead token; keeping it
    // until a resource server refuses it is the one choice the 401 already corrects.
    [TestMethod]
    public async Task ATokenWithoutALifetime_IsKeptUntilRefused()
    {
        // Given
        var clock = new StoppedClock();
        var identity = new StandInIdentity(StandInIdentity.Token("first", expiresIn: null), StandInIdentity.Token("second"));
        var source = Source(identity, clock);

        // When
        await source.GetTokenAsync(TestContext.CancellationToken);
        clock.Advance(TimeSpan.FromDays(1));
        var kept = await source.GetTokenAsync(TestContext.CancellationToken);
        var renewed = await source.RenewAsync(kept, TestContext.CancellationToken);

        // Then
        Assert.AreEqual("first", kept);
        Assert.AreEqual("second", renewed);
    }

    // Why: several activities arrive together on a cold start. Without the gate every one of them mints its own
    // token, and the burst is exactly what the per-client budget refuses.
    [TestMethod]
    public async Task CallersArrivingTogether_ShareOneRequest()
    {
        // Given
        var answer = new TaskCompletionSource();
        var identity = new StandInIdentity(StandInIdentity.Token("only")) { Gate = answer.Task };
        var source = Source(identity);

        // When
        var callers = Enumerable.Range(0, 8).Select(_ => source.GetTokenAsync(TestContext.CancellationToken)).ToList();
        answer.SetResult();
        var tokens = await Task.WhenAll(callers);

        // Then
        Assert.HasCount(1, identity.Requests);
        Assert.IsTrue(tokens.All(token => token == "only"));
    }

    // Why: the calls that set out with one token are refused together. Each renewing would mint a token per call,
    // only the last of which is kept, and the burst lands on the same per-client budget.
    [TestMethod]
    public async Task CallsRefusedTogether_RenewOnce()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("first"), StandInIdentity.Token("second"));
        var source = Source(identity);
        var refused = await source.GetTokenAsync(TestContext.CancellationToken);

        // When
        var renewals = await Task.WhenAll(
            source.RenewAsync(refused, TestContext.CancellationToken),
            source.RenewAsync(refused, TestContext.CancellationToken),
            source.RenewAsync(refused, TestContext.CancellationToken));

        // Then
        Assert.HasCount(2, identity.Requests);
        Assert.IsTrue(renewals.All(token => token == "second"));
    }

    // Why: inside a Temporal activity the exception is all anyone sees. The OAuth error in it is what tells a key
    // Identity does not hold from an account that requires delegation.
    [TestMethod]
    public async Task ARefusal_IsThrownWithTheOAuthError()
    {
        // Given
        var identity = new StandInIdentity(_ => StandInIdentity.Json(HttpStatusCode.BadRequest,
            """{"error":"invalid_grant","error_description":"This account acts only on a person's behalf."}"""));
        var source = Source(identity);

        // When
        var failure = await Assert.ThrowsExactlyAsync<TokenRefusedException>(
            () => source.GetTokenAsync(TestContext.CancellationToken));

        // Then
        Assert.AreEqual("drift-reconciler", failure.ClientId);
        StringAssert.Contains(failure.Message, "invalid_grant — This account acts only on a person's behalf.");
    }

    // Why: the 401 is the issuer's own answer to whether a token is still good, so it is retried — once, with a
    // renewed token and the same body. A second refusal is a permission or configuration problem, and looping on
    // it would turn a misconfiguration into load on the issuer.
    [TestMethod]
    public async Task ACallRefused_IsRetriedOnceWithARenewedToken()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("first"), StandInIdentity.Token("second"));
        var api = new StandInApi(HttpStatusCode.Unauthorized, HttpStatusCode.OK);
        using var client = Client(Source(identity), api);

        // When
        using var response = await client.PostAsync(
            "/graphql", new StringContent("""{"query":"{ me }"}""", Encoding.UTF8, "application/json"),
            TestContext.CancellationToken);

        // Then
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("Bearer first", api.Calls[0].Authorization);
        Assert.AreEqual("Bearer second", api.Calls[1].Authorization);
        Assert.AreEqual("""{"query":"{ me }"}""", api.Calls[1].Body);
        Assert.AreEqual("application/json; charset=utf-8", api.Calls[1].ContentType);
    }

    [TestMethod]
    public async Task ASecondRefusal_IsReturnedRatherThanRetried()
    {
        // Given
        var identity = new StandInIdentity(StandInIdentity.Token("first"), StandInIdentity.Token("second"));
        var api = new StandInApi(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.OK);
        using var client = Client(Source(identity), api);

        // When
        using var response = await client.GetAsync("/graphql", TestContext.CancellationToken);

        // Then
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.HasCount(2, api.Calls);
    }

    private static HttpClient Client(ServiceAccountTokenSource source, StandInApi api) =>
        new(new ServiceAccountTokenHandler(source) { InnerHandler = api })
        {
            BaseAddress = new Uri("https://api.lembos.test")
        };

    /// <summary>A resource server that answers with the statuses it was given, in order.</summary>
    private sealed class StandInApi(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        internal sealed record Call(string? Authorization, string Body, string? ContentType);

        public List<Call> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls.Add(new Call(
                request.Headers.Authorization?.ToString(),
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Content?.Headers.ContentType?.ToString()));

            return new HttpResponseMessage(statuses[Calls.Count - 1]);
        }
    }
}
