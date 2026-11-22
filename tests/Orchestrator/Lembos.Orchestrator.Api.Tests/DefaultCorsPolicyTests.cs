using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// What the shared CORS default actually permits.
/// </summary>
/// <remarks>
/// Asserted on the built policy rather than only over HTTP, because the HTTP tests can only observe a
/// <em>refusal</em> — and a refusal is also what a completely inert CORS registration looks like. Reading the
/// policy is what tells "no origins are allowed" apart from "this does nothing at all", which is the
/// difference between a fix and a test that passes for the wrong reason.
/// </remarks>
[TestClass]
public class DefaultCorsPolicyTests
{
    private static CorsPolicy PolicyFor(string? allowedOrigins)
    {
        var services = new ServiceCollection();
        services.AddDefaultCors(allowedOrigins);

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<CorsOptions>>().Value;

        return options.GetPolicy(options.DefaultPolicyName)
            ?? throw new InvalidOperationException("No default CORS policy was registered.");
    }

    // Why: THE change. An absent value used to mean AllowAnyOrigin, so a service nobody configured accepted
    // calls from anywhere — and the Orchestrator was exactly that service, in every environment.
    [TestMethod]
    public void NothingConfiguredAllowsNoOrigin()
    {
        var policy = PolicyFor(null);

        Assert.IsFalse(policy.AllowAnyOrigin, "An unconfigured service still allowed any origin.");
        Assert.IsEmpty(policy.Origins);
    }

    [TestMethod]
    public void AnEmptyValueAllowsNoOrigin()
    {
        var policy = PolicyFor("   ");

        Assert.IsFalse(policy.AllowAnyOrigin);
        Assert.IsEmpty(policy.Origins);
    }

    // Why: the counterpart that keeps the two above honest. If the registration were simply inert they would
    // pass and this would fail — so this is what makes "allows nothing" a statement about the policy rather
    // than about the absence of one.
    [TestMethod]
    public void ConfiguredOriginsAreAllowed()
    {
        var policy = PolicyFor("https://portal.example;https://admin.example");

        Assert.AreSequenceEqual(
            ["https://portal.example", "https://admin.example"], policy.Origins.ToList(), SequenceOrder.InAnyOrder);

        Assert.IsTrue(policy.SupportsCredentials, "A named-origin policy should still carry credentials.");
    }

    // Why: a wildcard stays reachable, but only by writing it. That is the whole point of the change — the
    // permissive branch is now something somebody chose and something a reviewer can grep for, rather than
    // the consequence of an unset key.
    [TestMethod]
    public void AWildcardIsStillHonouredWhenItIsWrittenOut()
    {
        var policy = PolicyFor("*");

        Assert.IsTrue(policy.AllowAnyOrigin);
        Assert.IsFalse(
            policy.SupportsCredentials,
            "A wildcard origin cannot carry credentials; the browser refuses the combination.");
    }
}
