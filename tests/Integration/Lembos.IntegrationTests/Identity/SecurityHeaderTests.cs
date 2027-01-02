using System.Net;
using Lembos.Identity.Client;
namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// That the Identity Server's endpoints carry browser protections, from middleware rather than a filter.
/// </summary>
/// <remarks>
/// Written when <c>SecurityHeadersFilter</c> was deleted. That filter was applied to <c>/account</c> and
/// <c>/connect</c> and appeared to be what protected them — but every header it wrote was guarded by "only if
/// absent", and <c>UseCspMiddleware</c> runs ahead of any endpoint and had already written all of them. The
/// one header it genuinely contributed was <c>X-Content-Security-Policy</c>, a pre-standard IE10 name nothing
/// reads.
/// <para>
/// So these assertions are the point of the deletion rather than a formality: they say the endpoints kept
/// what they had. Asserted over HTTP against the running host, because "which middleware wrote this" is
/// exactly the question a unit test cannot answer.
/// </para>
/// </remarks>
[TestClass]
public class SecurityHeaderTests
{
    public TestContext TestContext { get; set; } = null!;

    private static string Single(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values)
            ? string.Join(", ", values)
            : throw new AssertFailedException($"The response carried no {header} header.");

    // Why: the token endpoint is one of the two groups the deleted filter covered, so this is the assertion
    // that the deletion took nothing away.
    //
    // The request has to be a *valid* one. A malformed token request never reaches the app pipeline at all:
    // OpenIddict's own middleware sits ahead of everything, rejects it there and writes the error response
    // itself, so neither the CSP middleware nor the filter that used to be here ever ran for it. That is a
    // real gap — OpenIddict's protocol errors carry no security headers — but it is pre-existing, and it is
    // about JSON sent to a machine rather than anything a browser renders.
    [TestMethod]
    public async Task TheTokenEndpointCarriesTheBrowserProtections()
    {
        using var request = LembosApp.Tokens.CreateRequest(
            LembosApp.Machine("drift-reconciler"), TokenGrant.ClientCredentials(TokenGrant.PlatformScope));

        var response = await LembosApp.Client.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.CancellationToken));

        Assert.AreEqual("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.AreEqual("DENY", Single(response, "X-Frame-Options"));
        Assert.Contains("frame-ancestors 'none'", Single(response, "Content-Security-Policy"));
    }

    // Why: the other covered group, and a different endpoint shape — a GET that redirects rather than a form
    // POST. Both are served by the same middleware, which is the claim under test.
    [TestMethod]
    public async Task TheAccountSurfaceCarriesTheBrowserProtections()
    {
        var response = await LembosApp.Client.GetAsync("/account/login", TestContext.CancellationToken);

        Assert.AreEqual("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.AreEqual("DENY", Single(response, "X-Frame-Options"));
    }

    // Why: THE regression this batch is about. form-action was '*', justified for an OIDC posting mode this
    // platform does not use, on a policy that covers the sign-in page — so a browser would have let an
    // injected form post credentials anywhere. 'unsafe-eval' was there for the cookie service's eval() calls,
    // which are gone.
    [TestMethod]
    public async Task TheSignInPagesPolicyIsNotOpenToOtherOrigins()
    {
        var response = await LembosApp.Client.GetAsync("/account/login", TestContext.CancellationToken);
        var policy = Single(response, "Content-Security-Policy");

        Assert.Contains("form-action 'self'", policy);
        Assert.DoesNotContain("form-action *", policy, $"form-action is still open: {policy}");
        Assert.DoesNotContain("unsafe-eval", policy, $"'unsafe-eval' is still granted: {policy}");
        Assert.Contains("default-src 'self'", policy);
    }

    // Why: found in a browser, not by a test — and it would have broken every sign-in.
    //
    // The Portal's OIDC handler asks for response_mode=form_post, which is the ASP.NET Core default for the
    // code flow. A successful authorization is therefore answered by a self-submitting form that POSTs the
    // code to the Portal's /signin-oidc — a different origin from this one. Narrowing form-action to a bare
    // 'self', which looked like the obviously correct tightening, blocks that form: the user reaches the
    // login page, the password is accepted, and the flow stops with nothing rendered.
    //
    // So the directive has to name the client origins. This asserts both halves — that it is not a wildcard,
    // and that it is not so narrow that sign-in cannot complete.
    [TestMethod]
    public async Task TheSignInPolicyStillPermitsTheFormPostBackToTheClient()
    {
        var response = await LembosApp.Client.GetAsync("/account/login", TestContext.CancellationToken);
        var policy = Single(response, "Content-Security-Policy");

        var formAction = policy
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Single(directive => directive.StartsWith("form-action", StringComparison.Ordinal));

        Assert.IsFalse(formAction.Contains('*'), $"form-action is a wildcard again: {formAction}");

        var portalOrigin = LembosApp.PortalClient.BaseAddress!.GetLeftPart(UriPartial.Authority);

        Assert.Contains(portalOrigin, formAction,
            "The Portal's origin is not permitted as a form target, so the form_post authorization response "
            + "cannot reach it and sign-in cannot complete.");
    }

    // Why: an AI tool listens on any port of the person's machine, so the consent page has to allow them all. A page that
    // takes a password must not: the test above refuses the same wildcard there.
    [TestMethod]
    public async Task OnlyTheConsentPage_MayRedirectToAnyPortOfThePersonsMachine()
    {
        var consent = await LembosApp.Client.GetAsync("/connect/authorize/consent", TestContext.CancellationToken);
        var login = await LembosApp.Client.GetAsync("/account/login", TestContext.CancellationToken);

        Assert.Contains("http://127.0.0.1:*", Single(consent, "Content-Security-Policy"));
        Assert.DoesNotContain("http://127.0.0.1", Single(login, "Content-Security-Policy"));
    }

    // Why: the header the deleted filter actually added. Its absence is what proves the deletion took effect
    // rather than being papered over by something else re-adding it.
    [TestMethod]
    public async Task TheLegacyInternetExplorerHeaderIsGone()
    {
        var response = await LembosApp.Client.GetAsync("/account/login", TestContext.CancellationToken);

        Assert.IsFalse(
            response.Headers.Contains("X-Content-Security-Policy"),
            "The pre-standard IE10 header is still being written.");
    }
}
