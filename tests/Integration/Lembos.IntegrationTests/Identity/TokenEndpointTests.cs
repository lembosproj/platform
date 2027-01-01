using System.Net;
using System.Text.Json;
using Lembos.Identity.Client;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// What the token endpoint does with grants it does and does not implement.
/// </summary>
[TestClass]
public class TokenEndpointTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: the server advertises more grants than ExchangeTokenAsync has branches for — client_credentials
    // and hybrid were both enabled, seeded and validated while falling through to a throw. A throw is a 500,
    // which reads as an outage rather than a refusal, and that is exactly how both stayed unnoticed. This
    // pins the refusal as an OAuth error a caller can act on.
    [TestMethod]
    public async Task AnUnsupportedGrantTypeIsRefusedAsAnOAuthErrorRatherThanFaulting()
    {
        var response = await AskAsync();

        // Every admin sign-in in the suite spends this client's budget, so a refusal is waited out.
        if (response.StatusCode is HttpStatusCode.TooManyRequests)
        {
            await PlatformCalls.WaitOutRefusalAsync(response.Headers.RetryAfter?.Delta, TestContext.CancellationToken);
            response = await AskAsync();
        }

        Assert.AreNotEqual(
            HttpStatusCode.InternalServerError,
            response.StatusCode,
            "An unimplemented grant must not surface as a server fault.");

        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);
        var error = JsonDocument.Parse(body).RootElement.GetProperty("error").GetString();

        Assert.AreEqual("unsupported_grant_type", error);

        Task<HttpResponseMessage> AskAsync() => LembosApp.Client.PostAsync(
            "/connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:lembos:no-such-grant",
                ["client_id"] = "portal"
            }),
            TestContext.CancellationToken);
    }

    // Why: OpenIddict checks a client secret in middleware it registers ahead of everything Program.cs adds,
    // so a UseRateLimiter there never saw a guess — account lockout protected people, and nothing protected
    // the machine clients' secrets from an online guessing run. The limiter now runs ahead of OpenIddict,
    // and this is the only way to know it does: send more wrong secrets than the budget allows and expect
    // to be told to stop.
    //
    // From an address of its own, so the budget this spends is nobody else's: the forwarded headers are
    // honoured at the listener because the request arrives from the loopback, which is the one source a
    // Development host trusts (see IdentityListenerClient).
    [TestMethod]
    public async Task GuessingAClientSecretAtTheTokenEndpoint_IsRateLimited()
    {
        // The configured budget is 120 a minute; a few more, so the test fails on "never limited" rather than
        // on an off-by-one in the limit.
        const int attempts = 130;
        HttpStatusCode? limited = null;

        for (var attempt = 0; attempt < attempts && limited is null; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = "orchestrator",
                ["client_secret"] = $"not-the-secret-{attempt}",
                ["scope"] = "platform"
            });
            request.Headers.Add("X-Forwarded-For", "203.0.113.9");
            request.Headers.Add("X-Forwarded-Proto", "https");

            using var response = await LembosApp.IdentityListenerClient.SendAsync(request, TestContext.CancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                limited = response.StatusCode;
                Assert.IsNotNull(response.Headers.RetryAfter, "A 429 should say when to try again.");
                continue;
            }

            // Until the budget runs out, each guess is refused as a wrong secret — never accepted, never a fault.
            Assert.IsTrue(
                response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
                $"Attempt {attempt} answered {(int)response.StatusCode}.");
        }

        Assert.IsNotNull(limited, $"{attempts} wrong client secrets from one address were all answered; nothing is counting them.");
    }

    // Why: a guessing run that changes address for every try never trips the per-address budget. The client
    // it names is the one thing it cannot change, so that is the second budget — and the one that also stops
    // a single CI system in a retry loop from spending every address's budget on itself.
    [TestMethod]
    public async Task GuessingOneClientsSecretFromManyAddresses_IsRateLimitedPerClient()
    {
        // The configured budget is 30 a minute per client; a few more, so the test fails on "never limited"
        // rather than on an off-by-one in the limit.
        const int attempts = 40;
        HttpStatusCode? limited = null;

        for (var attempt = 0; attempt < attempts && limited is null; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = "execution-agent",
                ["client_secret"] = $"not-the-secret-{attempt}",
                ["scope"] = "platform"
            });
            // A different address every time, each one under the per-address budget by itself.
            request.Headers.Add("X-Forwarded-For", $"198.51.100.{attempt + 1}");
            request.Headers.Add("X-Forwarded-Proto", "https");

            using var response = await LembosApp.IdentityListenerClient.SendAsync(request, TestContext.CancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                limited = response.StatusCode;
                continue;
            }

            Assert.IsTrue(
                response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
                $"Attempt {attempt} answered {(int)response.StatusCode}.");
        }

        Assert.IsNotNull(limited, $"{attempts} wrong secrets for one client from {attempts} addresses were all answered; nothing counts them per client.");
    }

    // Why: every Portal session refreshes through the one portal client. While refreshes spent that client's budget of
    // 30 a minute, a few hundred people were enough for a routine refresh to be refused — and a refused refresh signs
    // its person out.
    [TestMethod]
    public async Task RefreshesThatSucceed_DoNotSpendTheClientsBudget()
    {
        // Given — signed in through the Portal's client, whose budget every admin sign-in in the suite spends; a refusal
        // there is waited out, so this stays a test of the refreshes rather than of what ran in the same minute
        var portal = ClientCredential.Secret("portal", "integration-tests-only");
        var signIn = TokenGrant.Password(LembosApp.AdminEmail, LembosApp.AdminPassword, TokenGrant.PlatformScope, "offline_access");
        var signedIn = await LembosApp.Tokens.RequestAsync(portal, signIn, TestContext.CancellationToken);

        if (signedIn.Status is HttpStatusCode.TooManyRequests)
        {
            await PlatformCalls.WaitOutRefusalAsync(signedIn.RetryAfter, TestContext.CancellationToken);
            signedIn = await LembosApp.Tokens.RequestAsync(portal, signIn, TestContext.CancellationToken);
        }

        Assert.IsTrue(signedIn.Issued, $"{(int)signedIn.Status} {signedIn.Describe()}");
        var refreshToken = signedIn.RefreshToken;
        Assert.IsNotNull(refreshToken, "The Portal's client was issued no refresh token.");

        // When — more refreshes within a minute than the client's budget allows, each with the token the last returned
        for (var refresh = 0; refresh < 35; refresh++)
        {
            var renewed = await LembosApp.Tokens.RequestAsync(
                portal, TokenGrant.Refresh(refreshToken), TestContext.CancellationToken);

            // Then
            Assert.IsTrue(renewed.Issued, $"Refresh {refresh} was refused: {renewed.Body}");
            refreshToken = renewed.RefreshToken ?? refreshToken;
        }
    }

    // Why: refreshes and code exchanges left the client's budget so that sessions and sign-ins stop competing for it,
    // yet each still presents the client's secret. Only their failures spend now, and this is the guessing run that
    // budget exists to stop, made through either grant from a new address each time.
    //
    // Under a client name of the test's own, so the budget this spends is nobody else's.
    [TestMethod]
    [DataRow("refresh_token", "refresh_token")]
    [DataRow("authorization_code", "code")]
    public async Task GuessingASecretThroughARedemption_IsRateLimitedPerClient(string grant, string redeemed)
    {
        // The client's budget is 30 a minute; a few more, so the test fails on "never limited".
        const int attempts = 40;
        HttpStatusCode? limited = null;

        for (var attempt = 0; attempt < attempts && limited is null; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = grant,
                ["client_id"] = $"guessing-through-{grant}",
                ["client_secret"] = $"not-the-secret-{attempt}",
                [redeemed] = $"made-up-{attempt}"
            });
            request.Headers.Add("X-Forwarded-For", $"192.0.2.{attempt + 1}");
            request.Headers.Add("X-Forwarded-Proto", "https");

            using var response = await LembosApp.IdentityListenerClient.SendAsync(request, TestContext.CancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                limited = response.StatusCode;
                Assert.IsNotNull(response.Headers.RetryAfter, "A 429 should say when to try again.");
                continue;
            }

            Assert.IsTrue(
                response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
                $"Attempt {attempt} answered {(int)response.StatusCode}.");
        }

        Assert.IsNotNull(limited, $"{attempts} {grant} grants with wrong secrets were all answered; their failures are not counted.");
    }

    // Why: the discovery document is how a client learns which grants to attempt. It is also the cheapest
    // possible check that the host started, migrated and seeded — everything else here depends on that.
    [TestMethod]
    public async Task TheDiscoveryDocumentIsServed()
    {
        var response = await LembosApp.Client.GetAsync(
            "/.well-known/openid-configuration", TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);
        var document = JsonDocument.Parse(body).RootElement;

        Assert.Contains("/connect/token", document.GetProperty("token_endpoint").GetString()!);
    }

    // Why: a person reaches the API from a script or a tool as themselves, through the device flow, and every
    // installation registers the client for it. Its registration, its grant and the scope that reaches the API are
    // only proved by asking: a missing permission answers unauthorized_client, not authorization_pending.
    [TestMethod]
    public async Task TheCliClient_StartsADeviceSignIn_AndIsToldToWaitForThePerson()
    {
        var started = await LembosApp.Client.PostAsync(
            "/connect/device",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = "lembos-cli",
                ["scope"] = "openid offline_access platform"
            }),
            TestContext.CancellationToken);
        var device = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.CancellationToken)).RootElement;

        Assert.AreEqual(HttpStatusCode.OK, started.StatusCode, device.ToString());
        Assert.IsFalse(string.IsNullOrEmpty(device.GetProperty("user_code").GetString()));
        Assert.Contains("/connect/verify", device.GetProperty("verification_uri").GetString()!);

        var polled = await LembosApp.Client.PostAsync(
            "/connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = "lembos-cli",
                ["device_code"] = device.GetProperty("device_code").GetString()!
            }),
            TestContext.CancellationToken);
        var error = JsonDocument.Parse(await polled.Content.ReadAsStringAsync(TestContext.CancellationToken))
            .RootElement.GetProperty("error").GetString();

        Assert.AreEqual("authorization_pending", error);
    }

    // Why: the device's code is approved by a person, and the consent page once opened for an anonymous browser.
    // Approving it there failed with nobody to issue the token to, a server error instead of a sign-in.
    [TestMethod]
    public async Task FollowingADeviceCode_WithoutASignIn_LeadsToTheSignInPage()
    {
        var started = await LembosApp.Client.PostAsync(
            "/connect/device",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = "lembos-cli",
                ["scope"] = "openid platform"
            }),
            TestContext.CancellationToken);
        var userCode = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.CancellationToken))
            .RootElement.GetProperty("user_code").GetString()!;

        var followed = await LembosApp.Client.GetAsync(
            $"/connect/verify?user_code={Uri.EscapeDataString(userCode)}", TestContext.CancellationToken);
        var landed = (int)followed.StatusCode is >= 300 and < 400
            ? followed.Headers.Location!.ToString()
            : followed.RequestMessage!.RequestUri!.ToString();

        Assert.Contains("/account/login", landed);
    }
}
