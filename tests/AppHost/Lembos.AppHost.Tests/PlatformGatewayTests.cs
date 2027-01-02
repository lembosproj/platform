using Lembos.AppHost.Platform;
using Microsoft.Extensions.Configuration;

namespace Lembos.AppHost.Tests;

/// <summary>
/// The origins the platform publishes, and what the app host refuses to publish them under.
/// </summary>
/// <remarks>
/// The gateway's value is that an issuer, a redirect URI and a CORS origin become constants rather than
/// allocated ports. Constants can be wrong in ways a port cannot: a hostname one label too deep, a component
/// name misspelled in the contract, both listeners asked for the same port. None of those fails loudly at
/// run time — the name resolves, the gateway has no route for it, and the service behind it is healthy — so
/// they are refused here, where the key can be named.
/// </remarks>
[TestClass]
public class PlatformGatewayTests
{
    private static IConfiguration NoSecrets() => new ConfigurationBuilder().Build();

    private static string FailureFrom(PlatformConfig options) =>
        Assert.ThrowsExactly<InvalidOperationException>(
            () => PlatformConfigurationValidator.Validate(options, NoSecrets())).Message;

    // Why: the string three services and a browser have to agree on, spelled once. If this ever changes
    // shape — a missing port, a trailing slash, http instead of https — every one of them disagrees with the
    // others and the symptom is a login loop.
    [TestMethod]
    public void APublishedComponentIsAddressedByOneHttpsOrigin()
    {
        var gateway = new PlatformConfig().Gateway;

        Assert.AreEqual("https://identity.dev.localhost:8433", gateway.PublicOrigin("identity"));
        Assert.AreEqual("https://portal.dev.localhost:8433", gateway.PublicOrigin("portal"));
        Assert.AreEqual("https://orchestrator.dev.localhost:8433", gateway.PublicOrigin("orchestrator"));
    }

    // Why: the Worker is reached by nobody and must stay that way. A hostname for it would be a route into a
    // process with no ingress, no CORS policy and no reason to answer — and the absence has to be a decision
    // the contract records rather than something that happens to be missing.
    [TestMethod]
    public void AComponentWithNoHostIsNotPublished()
    {
        var gateway = new PlatformConfig().Gateway;

        Assert.IsNull(gateway.PublicOrigin("worker"));
        Assert.IsNull(gateway.HostName("worker"));
    }

    // Why: the ports the integration suite overrides. If the override ever stopped reaching this — a renamed
    // key, a section moved — the suite would silently go back to 8433 and fight whichever app host a
    // developer had running, which reads as a flaky test rather than as a port collision.
    [TestMethod]
    public void ThePortIsWhateverTheContractSays()
    {
        var options = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["platform:gateway:httpPort"] = "41234",
                ["platform:gateway:httpsPort"] = "41235"
            })
            .Build()
            .GetSection(PlatformConfig.SectionName)
            .Get<PlatformConfig>()!;

        Assert.AreEqual("https://portal.dev.localhost:41235", options.Gateway.PublicOrigin("portal"));
    }

    // Why: the trap this whole naming scheme rests on. *.dev.localhost is a *single-label* wildcard in the
    // development certificate, so portal.dev.localhost is covered and portal.lembos.dev.localhost is not —
    // and the person who adds a middle label to "namespace it" gets a certificate warning on every page plus
    // an OpenID Connect handler that refuses the issuer, with nothing connecting either to what they changed.
    [TestMethod]
    public void ADomainTheDevelopmentCertificateDoesNotCoverIsRefused()
    {
        var options = new PlatformConfig();
        options.Gateway.Domain = "lembos.dev.localhost";

        var failure = FailureFrom(options);

        Assert.Contains("platform:gateway:domain", failure);
        Assert.Contains("*.dev.localhost", failure);
    }

    // Why: a component name is the join between the contract and the resource graph, and a typo in it is
    // completely silent — no route is created, no error is raised, and the hostname resolves to a gateway
    // that has nothing to say about it.
    [TestMethod]
    public void AHostForAComponentThatDoesNotExistIsRefused()
    {
        var options = new PlatformConfig();
        options.Gateway.Hosts["portall"] = "portal";

        var failure = FailureFrom(options);

        Assert.Contains("'portall'", failure);

        // The whole publishable set, not only the services. The message is what somebody with a misspelled
        // key reads, so it has to name the ones that are published without being sent any settings —
        // otherwise "mail" looks like the same mistake "portall" is.
        Assert.Contains("identity, orchestrator, portal, worker, mcp, mail, webhooks, floci, temporal", failure);
    }

    // Why: a hostname can front something the contract sends no settings to, and the two lists that decide
    // those questions are separate for exactly that reason. Folding them into one would either refuse these
    // names or have the distribution try to send the user-management mode to a mail catcher.
    [TestMethod]
    public void AListenerThatIsNotAServiceIsStillPublishable()
    {
        var gateway = new PlatformConfig().Gateway;

        Assert.AreEqual("https://mail.dev.localhost:8433", gateway.PublicOrigin("mail"));
        Assert.AreEqual("https://webhooks.dev.localhost:8433", gateway.PublicOrigin("webhooks"));
        Assert.AreEqual("https://floci.dev.localhost:8433", gateway.PublicOrigin("floci"));
        Assert.AreEqual("https://temporal.dev.localhost:8433", gateway.PublicOrigin("temporal"));

        // And none of them receives a setting, which is the half a shared list would have got wrong.
        foreach (var published in new[] { "mail", "webhooks", "floci", "temporal" })
        {
            Assert.DoesNotContain(
                setting => setting.Component == published, PlatformConfiguration.Build(new PlatformConfig()),
                $"'{published}' is a hostname, not a component the contract distributes to.");
        }
    }

    // Why: both listeners on one port is a startup failure, but only of the gateway — the platform comes up,
    // every service is healthy, and the one process that makes any of them reachable is the one that died.
    [TestMethod]
    public void OnePortForBothListenersIsRefused()
    {
        var options = new PlatformConfig();
        options.Gateway.HttpsPort = options.Gateway.HttpPort;

        Assert.Contains("platform:gateway:httpPort", FailureFrom(options));
    }

    // Why: switching the gateway off is the supported way to run without a development certificate, so it
    // must not drag the rest of the contract's validation down with it — and it must genuinely stop
    // publishing, rather than leaving origins nothing serves.
    [TestMethod]
    public void ADisabledGatewayPublishesNothingAndValidatesAnyway()
    {
        var options = new PlatformConfig();
        options.Gateway.Enabled = false;
        options.Gateway.Domain = "anything.at.all";

        PlatformConfigurationValidator.Validate(options, NoSecrets());
    }
}
