using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// A client's own refresh-token lifetime, from the shipped registry to the setting OpenIddict reads.
/// </summary>
[TestClass]
public class ClientRefreshTokenLifetimeTests
{
    // Why: the Portal's sign-in lapses after eight hours idle. A refresh token outliving it is a session nobody
    // holds any more — listed on the account page and usable for the rest of the server's fortnight — which is
    // how a dozen of them piled up for one person in a day.
    [TestMethod]
    public void ThePortalsRefreshTokensLapseWithItsSignIn()
    {
        var portal = Shipped().OpenIdConnect.Applications["portal"];

        var descriptor = OpenIdConnectSeeder.BuildDescriptor("portal", portal, [new Uri("https://portal.test")]);

        Assert.AreEqual("08:00:00", descriptor.Settings[OpenIddictConstants.Settings.TokenLifetimes.RefreshToken]);
    }

    // Why: a client that says nothing keeps the server's lifetime. Writing a setting for it anyway would pin it
    // to whatever this code thought the default was, and drift when the server's changed.
    [TestMethod]
    public void AClientThatSaysNothingKeepsTheServersLifetime()
    {
        var descriptor = OpenIdConnectSeeder.BuildDescriptor(
            "other", new OpenIdConnectApplicationConfig { GrantTypes = ["authorization_code", "refresh_token"] }, []);

        Assert.IsFalse(descriptor.Settings.ContainsKey(OpenIddictConstants.Settings.TokenLifetimes.RefreshToken));
    }

    private static IdentityServerConfig Shipped()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .Build();

        var config = new IdentityServerConfig();
        configuration.Bind(config);
        return config;
    }
}
