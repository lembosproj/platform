namespace Lembos.IntegrationTests;

/// <summary>
/// What a browser is told when it loads the Portal.
/// </summary>
/// <remarks>
/// The Portal served none of these headers at all. <c>UseCspMiddleware</c> has always been in
/// Lembos.Components and the Identity Server has always called it — so the host carrying an eight-hour
/// session and the whole administrative surface was the one shipping without a Content-Security-Policy,
/// framable by anyone. Nothing was wrong with the middleware; the call was never made.
/// <para>
/// Asserted against the running host rather than by inspecting the pipeline, because "is this actually on the
/// response" is the only form of the question that matters.
/// </para>
/// </remarks>
[TestClass]
public class PortalHeaderTests
{
    public TestContext TestContext { get; set; } = null!;

    private async Task<HttpResponseMessage> RootAsync() =>
        await LembosApp.PortalClient.GetAsync("/", TestContext.CancellationToken);

    private static string Single(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values)
            ? string.Join(", ", values)
            : throw new AssertFailedException($"The Portal served no {header} header.");

    // Why: the whole finding, in one assertion. An anonymous GET of the root is what an attacker's frame
    // would issue, and it used to come back with nothing to stop it.
    [TestMethod]
    public async Task ThePortalCannotBeFramed()
    {
        var response = await RootAsync();

        Assert.AreEqual("DENY", Single(response, "X-Frame-Options"));
        Assert.Contains("frame-ancestors 'none'", Single(response, "Content-Security-Policy"));
    }

    // Why: the tightening this batch made, on the host it matters most for. form-action was '*' — an injected
    // form could have posted anywhere — and 'unsafe-eval' was granted for a cookie helper that no longer
    // uses eval.
    [TestMethod]
    public async Task ThePortalPolicyIsTightened()
    {
        var policy = Single(await RootAsync(), "Content-Security-Policy");

        Assert.Contains("form-action 'self'", policy);
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.DoesNotContain("unsafe-eval", policy, $"'unsafe-eval' is still granted: {policy}");
    }

    // Why: the rest of the set, which is cheap to assert and would otherwise only be noticed missing by
    // someone reading the pipeline.
    [TestMethod]
    public async Task ThePortalSendsTheRemainingProtections()
    {
        var response = await RootAsync();

        Assert.AreEqual("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.AreEqual("strict-origin-when-cross-origin", Single(response, "Referrer-Policy"));
        Assert.Contains("camera=()", Single(response, "Permissions-Policy"));
    }
}
