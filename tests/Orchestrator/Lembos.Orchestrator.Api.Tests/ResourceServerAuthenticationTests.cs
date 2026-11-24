using Lembos.ServiceDefaults.Api.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Validation;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>Where the API asks Identity about a token, and which issuer it checks the token against.</summary>
[TestClass]
public class ResourceServerAuthenticationTests
{
    private const string PublicUrl = "https://identity.acme.example/";
    private const string ServiceUrl = "https://lembos-identity:8443";

    private static ResourceServerConfig Config(string internalUrl = "") => new()
    {
        Url = PublicUrl,
        InternalUrl = internalUrl,
        Audience = "orchestrator",
        ClientId = "orchestrator",
        ClientSecret = "rendered-by-test"
    };

    private static OpenIddictValidationOptions ValidationOptions(ResourceServerConfig config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResourceServerAuthentication(config);

        return services.BuildServiceProvider().GetRequiredService<IOptionsMonitor<OpenIddictValidationOptions>>()
            .CurrentValue;
    }

    // Why: through the public origin, a broken ingress route stops every request the API serves, although Identity
    // is running (ADR009). The document fetched in the cluster names introspection there as well.
    [TestMethod]
    public void WithAnInternalUrl_DiscoveryGoesThere_AndTheIssuerStaysPublic()
    {
        var options = ValidationOptions(Config(ServiceUrl));

        Assert.AreEqual(
            new Uri("https://lembos-identity:8443/.well-known/openid-configuration"),
            options.ConfigurationEndpoint);
        Assert.AreEqual(new Uri(PublicUrl), options.Issuer, "Every token names the public issuer.");
    }

    [TestMethod]
    public void WithoutAnInternalUrl_DiscoveryGoesToTheIssuer()
    {
        var options = ValidationOptions(Config());

        Assert.AreEqual(new Uri($"{PublicUrl}.well-known/openid-configuration"), options.ConfigurationEndpoint);
    }

    // Why: a relative address would resolve against nothing the operator meant, and the failure would show only as
    // every request refused, long after startup said nothing.
    [TestMethod]
    [DataRow("lembos-identity:8443")]
    [DataRow("ftp://lembos-identity")]
    public void AnInternalUrlThatIsNotAnHttpAddress_IsRefused(string internalUrl)
    {
        Assert.Contains(
            problem => problem.Contains("InternalUrl", StringComparison.Ordinal),
            Config(internalUrl).Validate());
    }
}
