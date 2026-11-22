using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Which registered OAuth clients the seeder reports as no longer declared.
/// </summary>
/// <remarks>
/// The seeder adds and updates; it never deletes. So removing a client from configuration leaves it
/// registered — with its secret and its redirect URIs — and still able to obtain tokens. The warning is the
/// only thing that makes retiring one a visible act rather than an invisible omission, which is why the
/// decision behind it is asserted here instead of trusted.
/// </remarks>
[TestClass]
public class UndeclaredClientTests
{
    private static IdentityServerConfig Declaring(params string[] clientIds)
    {
        var config = new IdentityServerConfig();

        foreach (var clientId in clientIds)
            config.OpenIdConnect.Applications[clientId] = new OpenIdConnectApplicationConfig();

        return config;
    }

    // Why: the case that prompted this. orchestrator-reference-ui existed for a reference UI that no longer
    // ships; deleting its configuration left it registered and usable, and nothing said so.
    [TestMethod]
    public void AClientNoLongerInConfigurationIsReported()
    {
        var undeclared = OpenIdConnectSeeder.Undeclared(
            ["portal", "orchestrator", "orchestrator-reference-ui"],
            Declaring("portal", "orchestrator"));

        Assert.AreSequenceEqual(["orchestrator-reference-ui"], undeclared.ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: the machine clients are derived from Core rather than configured, so a settings file that never
    // mentions them is correct. Counting them as undeclared would warn about all three on every start, and a
    // warning that always fires is one nobody reads — which would cost exactly the case above.
    [TestMethod]
    public void ServiceAccountClientsAreNeverReported()
    {
        var registered = BuiltInServiceAccounts.All.Select(account => account.ClientId).ToList();

        var undeclared = OpenIdConnectSeeder.Undeclared(registered, Declaring("portal"));

        Assert.IsEmpty(undeclared,
            $"Reported {string.Join(", ", undeclared)}, which Core declares.");
    }

    // Why: a team's machine is registered by the identity sync, not by configuration, and the first restart
    // after one was created warned that its client was no longer declared — on every start, for every team
    // account, which is the warning nobody reads. The account the client authenticates as is its declaration.
    [TestMethod]
    public void ATeamsServiceAccountClientIsNeverReported()
    {
        var undeclared = OpenIdConnectSeeder.Undeclared(
            ["portal", "ci-199b7d"], Declaring("portal"), owned: ["ci-199b7d"]);

        Assert.IsEmpty(undeclared, $"Reported {string.Join(", ", undeclared)}, which the Orchestrator owns.");
    }

    // Why: a clean installation must be silent. Anything else trains an operator to ignore the warning.
    [TestMethod]
    public void NothingIsReportedWhenEverythingIsDeclared()
    {
        var declared = Declaring("portal", "orchestrator");
        var registered = declared.OpenIdConnect.Applications.Keys
            .Concat(BuiltInServiceAccounts.All.Select(account => account.ClientId));

        Assert.IsEmpty(OpenIdConnectSeeder.Undeclared(registered, declared));
    }
}
