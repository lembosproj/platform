using System.Net;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Whose forwarded headers a host believes.
/// </summary>
/// <remarks>
/// Asserted on the built <see cref="ForwardedHeadersOptions"/> rather than over HTTP, for the reason the CORS
/// tests are: a request through the middleware can only show that an address was or was not rewritten, and
/// "not rewritten" is also what an inert registration looks like. The option lists say which sources are
/// trusted, which is the decision.
/// </remarks>
[TestClass]
public class ForwardedHeadersTests
{
    private static WebApplicationBuilder Builder(string environment, params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });

        builder.Configuration.AddInMemoryCollection(
            settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)));

        return builder;
    }

    private static ForwardedHeadersOptions OptionsOf(WebApplicationBuilder builder)
    {
        builder.AddHeadersForwarding();

        return builder.Services.BuildServiceProvider()
            .GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
    }

    // Why: THE change. Every address used to be trusted, so any pod that reached a listener could say it was
    // anyone — and Identity rate-limited the address it was told rather than the one it was talking to.
    [TestMethod]
    public void OutsideDevelopment_NothingConfigured_RefusesToStart()
    {
        var builder = Builder("Production");

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddHeadersForwarding());

        Assert.Contains("ForwardedHeaders:KnownNetworks", refusal.Message);
        Assert.Contains("TrustAnySource", refusal.Message);
    }

    // Why: the app host's gateway connects from the loopback address, so a clean checkout has to work with
    // nothing configured — and must trust nothing more than that.
    [TestMethod]
    public void InDevelopment_NothingConfigured_TrustsTheLoopbackAlone()
    {
        var options = OptionsOf(Builder("Development"));

        Assert.IsTrue(
            options.KnownIPNetworks.Any(network => network.Contains(IPAddress.Loopback)),
            "The loopback network is not trusted, so the app host's own gateway would be ignored.");
        Assert.IsFalse(
            options.KnownIPNetworks.Any(network => network.Contains(IPAddress.Parse("10.0.0.1"))),
            "A private network is trusted that nobody named.");
        Assert.Contains(IPAddress.IPv6Loopback, options.KnownProxies);
    }

    [TestMethod]
    public void ConfiguredNetworksAndProxies_AreTrustedBesideTheLoopback()
    {
        var options = OptionsOf(Builder(
            "Production",
            ("ForwardedHeaders:KnownNetworks:0", "10.42.0.0/16"),
            ("ForwardedHeaders:KnownProxies:0", "192.0.2.10")));

        Assert.IsTrue(options.KnownIPNetworks.Any(network => network.Contains(IPAddress.Parse("10.42.7.3"))));
        Assert.IsTrue(options.KnownIPNetworks.Any(network => network.Contains(IPAddress.Loopback)));
        Assert.Contains(IPAddress.Parse("192.0.2.10"), options.KnownProxies);
        Assert.IsFalse(
            options.KnownIPNetworks.Any(network => network.Contains(IPAddress.Parse("10.43.0.1"))),
            "An address outside the named network is trusted.");
    }

    // Why: the old behaviour is still reachable, and only by saying so.
    [TestMethod]
    public void TrustAnySource_ClearsEveryRestriction()
    {
        var options = OptionsOf(Builder("Production", ("ForwardedHeaders:TrustAnySource", "true")));

        Assert.IsEmpty(options.KnownIPNetworks);
        Assert.IsEmpty(options.KnownProxies);
    }

    // Why: a network that does not parse would otherwise fail inside the options callback, at the first
    // request, naming neither the key nor the value.
    [TestMethod]
    public void AMalformedNetwork_IsRefusedByName()
    {
        var builder = Builder("Production", ("ForwardedHeaders:KnownNetworks:0", "ingress-nginx"));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddHeadersForwarding());

        Assert.Contains("ForwardedHeaders:KnownNetworks", refusal.Message);
        Assert.Contains("ingress-nginx", refusal.Message);
    }

    [TestMethod]
    public void TrustAnySourceBesideANamedNetwork_IsRefused()
    {
        var builder = Builder(
            "Production",
            ("ForwardedHeaders:TrustAnySource", "true"),
            ("ForwardedHeaders:KnownNetworks:0", "10.42.0.0/16"));

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddHeadersForwarding());

        Assert.Contains("not both", refusal.Message);
    }

    // Why: Traefik forwards a WebSocket upgrade's scheme as "wss". Read as insecure, Identity's HTTPS redirection
    // answered the Blazor circuit's upgrade 500, and no interactive Identity page worked behind Traefik (found in the
    // AKS install test of 1.0.0-rc.1).
    [TestMethod]
    [DataRow("wss", "https")]
    [DataRow("ws", "http")]
    [DataRow("https", "https")]
    [DataRow("http", "http")]
    public async Task AForwardedWebSocketScheme_IsReadAsTheHttpSchemeItIsCarriedOver(string forwarded, string read)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = forwarded;
        string? seen = null;

        await ForwardedHeadersStartupFilter.WebSocketSchemeAsHttp(context, next =>
        {
            seen = next.Request.Scheme;
            return Task.CompletedTask;
        });

        Assert.AreEqual(read, seen);
    }
}
