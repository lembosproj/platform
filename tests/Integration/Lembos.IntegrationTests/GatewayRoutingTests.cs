using System.Text.Json;

namespace Lembos.IntegrationTests;

/// <summary>
/// What answers on the hostnames the platform publishes.
/// </summary>
/// <remarks>
/// Every other test in this suite talks to a service through the endpoint the app host allocated it, which is
/// the right way to ask a service a question about itself and no way at all to ask whether the platform is
/// reachable. Those are different questions: a service can be perfectly healthy behind a gateway that routes
/// its hostname nowhere, and the first thing anybody would notice is that they cannot sign in.
/// <para>
/// So these tests go the long way round — real hostname, real TLS, real reverse proxy — and the thing they
/// assert is agreement. The issuer Identity puts in its discovery document has to be the origin the browser
/// asked on, or the Portal's OpenID Connect handler rejects every token it is issued.
/// </para>
/// </remarks>
[TestClass]
public class GatewayRoutingTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// A client that resolves and validates like a browser would.
    /// </summary>
    /// <remarks>
    /// No handler, no certificate callback, no <c>*.localhost</c> mapping. That is the point: every
    /// <c>*.localhost</c> name resolves to the loopback address on its own, and the ASP.NET Core development
    /// certificate carries <c>*.dev.localhost</c>, so a stock client reaching a stock server is exactly the
    /// arrangement being tested. A handler that skipped validation here would leave the one thing this file
    /// exists to prove untested.
    /// </remarks>
    private static HttpClient Browser() => new() { Timeout = TimeSpan.FromSeconds(30) };

    // Why: the route, the certificate and the hostname, in one call. Any of the three being wrong fails here
    // — and each of them fails everywhere else as "sign-in is broken", with nothing pointing at the gateway.
    [TestMethod]
    public async Task EachPublishedServiceAnswersOnItsOwnHostname()
    {
        using var browser = Browser();

        foreach (var component in new[] { "identity", "orchestrator", "portal" })
        {
            var response = await browser.GetAsync(
                new Uri(LembosApp.PublicOrigin(component), "/alive"), TestContext.CancellationToken);

            Assert.IsTrue(
                response.IsSuccessStatusCode,
                $"{component} did not answer on {LembosApp.PublicOrigin(component)}: {response.StatusCode}.");
        }
    }

    // Why: the reason the gateway exists. The issuer is a string a browser and three servers have to agree
    // on, and it used to be an allocated port — correct only inside one run of one app host. If this ever
    // returns the address of Identity's own endpoint again, every redirect the Portal builds points at a host
    // no browser can reach, and the failure surfaces as a login loop rather than as a configuration mistake.
    [TestMethod]
    public async Task IdentityIssuesTokensUnderTheOriginItIsReachedOn()
    {
        using var browser = Browser();

        var discovery = await browser.GetStringAsync(
            new Uri(LembosApp.PublicOrigin("identity"), "/.well-known/openid-configuration"),
            TestContext.CancellationToken);

        var issuer = JsonDocument.Parse(discovery).RootElement.GetProperty("issuer").GetString();

        Assert.AreEqual(
            LembosApp.PublicOrigin("identity").AbsoluteUri.TrimEnd('/'),
            issuer?.TrimEnd('/'),
            "Identity's issuer must be the origin it is reached on, not the endpoint it happens to bind.");
    }

    // Why: a hostname with no route is the shape a typo takes, and the gateway's own address is the one
    // everybody types out of habit. Answering it with the list of hostnames that do work is worth more than
    // a bare 404 — and asserting it keeps the index from quietly being shadowed by a catch-all route.
    [TestMethod]
    public async Task TheGatewayItselfListsWhatItServes()
    {
        using var browser = Browser();

        var page = await browser.GetStringAsync(
            new Uri($"https://localhost:{LembosApp.PublicOrigin("identity").Port}/"),
            TestContext.CancellationToken);

        foreach (var component in new[] { "identity", "orchestrator", "portal" })
            Assert.Contains($"{component}.dev.localhost", page);
    }

    // Why: the index above is mapped at a literal "/", and a literal outranks the catch-all pattern every
    // proxied route matches on. Unconstrained, it therefore answers the root of every published hostname —
    // the Portal's landing page becomes the gateway's link list, on a 200, carrying none of the Portal's
    // security headers. Nothing errors and nothing logs; the wrong page is simply served, and only at "/",
    // which is the one path everybody opens first.
    [TestMethod]
    public async Task TheGatewaysOwnIndexDoesNotShadowAPublishedRoot()
    {
        using var browser = Browser();

        var page = await browser.GetStringAsync(
            LembosApp.PublicOrigin("portal"), TestContext.CancellationToken);

        Assert.DoesNotContain(
            "Lembos development gateway", page,
            "The gateway's index page is answering the Portal's root instead of the Portal.");
    }
}
