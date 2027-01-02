using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>The client a person's AI tool signs in through, read from the shipped appsettings.json.</summary>
[TestClass]
public class McpClientTests
{
    private const string Client = "OpenIdConnect:Applications:lembos-mcp";
    private static readonly (string, string) Address = ($"{Client}:BaseUrl", "https://mcp.example.org");

    // Why: everybody's tool uses this one public client, so what it may ask for is the same for all of them. With the
    // platform scope its token would work at the API as the person, past the AI Agent Runner and its limits (ADR006).
    [TestMethod]
    public void ItsTokensAreForTheMcpServerAlone()
    {
        var config = TemporalUiClientTests.Shipped(Address);
        var client = config.OpenIdConnect.Applications["lembos-mcp"];

        Assert.AreSequenceEqual(["offline_access", "mcp"], client.Scopes);
        Assert.AreSequenceEqual(["mcp"], config.OpenIdConnect.Scopes["mcp"].Resources);
        Assert.AreEqual("agent-runner", client.ActsThrough);
        Assert.IsEmpty(Failures(config));
    }

    // Why: a tool sends the server's address with every sign-in, and OpenIddict refuses one the client was not given.
    // Without a secret, PKCE is all that keeps an intercepted code from being spent by somebody else.
    [TestMethod]
    public void ItsRegistrationNamesTheServer_AndRequiresPkce()
    {
        var descriptor = Describe(TemporalUiClientTests.Shipped(Address));

        Assert.AreEqual(OpenIddictConstants.ClientTypes.Public, descriptor.ClientType);
        Assert.Contains("rsrc:https://mcp.example.org/mcp", descriptor.Permissions);
        Assert.Contains(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange, descriptor.Requirements);
    }

    // Why: all AI tools are this one client, so a remembered answer for one would let any other in unasked, such as a
    // hosted tool somebody was sent a link for.
    [TestMethod]
    public void APersonIsAskedAboutEveryTool()
    {
        Assert.AreEqual(
            OpenIddictConstants.ConsentTypes.Systematic, Describe(TemporalUiClientTests.Shipped(Address)).ConsentType);
    }

    // Why: an installation may run no MCP server. It must start, and must not keep a client for one.
    [TestMethod]
    public void WithoutAnAddress_ItCountsAsRetired()
    {
        var config = TemporalUiClientTests.Shipped();

        Assert.IsEmpty(Failures(config));
        Assert.Contains("lembos-mcp", OpenIdConnectSeeder.Undeclared(["lembos-mcp"], config));
    }

    // Why: configuration merges lists by position. In the shipped list, an operator's first address would replace
    // the one Claude Code comes back to.
    [TestMethod]
    public void AnAddressTheOperatorAdds_JoinsTheShippedOnes()
    {
        var shipped = TemporalUiClientTests.Shipped().OpenIdConnect.Applications["lembos-mcp"].RedirectUris;
        var config = TemporalUiClientTests.Shipped(
            Address, ($"{Client}:AdditionalRedirectUris:0", "https://tool.example.org/callback"));

        var registered = Describe(config).RedirectUris.Select(uri => uri.OriginalString).ToList();

        Assert.IsNotEmpty(shipped);
        foreach (var uri in shipped.Append("https://tool.example.org/callback"))
            Assert.Contains(uri, registered);
    }

    // Why: browsers check where the consent form's answer is redirected. An address missing here leaves the person on
    // a page that does nothing when they press "Yes".
    [TestMethod]
    public void TheConsentFormMayRedirectToEveryAddress()
    {
        var config = TemporalUiClientTests.Shipped(
            Address,
            ($"{Client}:AdditionalRedirectUris:0", "https://tool.example.org/callback"),
            ($"{Client}:RedirectUris:4", "editor://tool/callback"));

        Assert.AreSequenceEqual(
            ["http://localhost:*", "http://127.0.0.1:*", "editor:", "https://tool.example.org"],
            config.OpenIdConnect.Applications["lembos-mcp"].RedirectSources);
    }

    [TestMethod]
    [DataRow("AdditionalRedirectUris:0", "/callback", "absolute")]
    [DataRow("AdditionalRedirectUris:0", "https://tool.example.org/callback#part", "fragment")]
    [DataRow("AdditionalRedirectUris:0", "http://tool.example.org/callback", "loopback")]
    [DataRow("AdditionalRedirectUris:0", "editor://tool/callback", "https")]
    [DataRow("ConsentType", "explicit", "systematic")]
    [DataRow("ActsThrough", "agent-runer", "ActsThrough")]
    [DataRow("ActsThrough", "execution-agent", "ActsThrough")]
    public void ASettingThatCouldNeverWork_IsRefusedAtStartup(string setting, string value, string because)
    {
        var config = TemporalUiClientTests.Shipped(Address, ($"{Client}:{setting}", value));

        Assert.Contains(because, Assert.ContainsSingle(Failures(config)));
    }

    private static OpenIddictApplicationDescriptor Describe(IdentityServerConfig config) =>
        OpenIdConnectSeeder.BuildDescriptor(
            "lembos-mcp", config.OpenIdConnect.Applications["lembos-mcp"], [new Uri(Address.Item2)]);

    private static IReadOnlyList<string> Failures(IdentityServerConfig config) =>
    [
        .. (new IdentityServerConfigValidator(new ProductionHost()).Validate(null, config).Failures ?? [])
            .Where(failure => failure.StartsWith(Client, StringComparison.Ordinal))
    ];

    private sealed class ProductionHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Lembos.Identity.Server";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
