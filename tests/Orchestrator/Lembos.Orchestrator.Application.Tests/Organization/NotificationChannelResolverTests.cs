using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>Which channels an installation offers besides the inbox, from the credentials it declares (ADR019).</summary>
[TestClass]
public class NotificationChannelResolverTests
{
    private static IReadOnlyList<NotificationChannel> Offered(params (string Name, InstallationCredentialConfig Entry)[] declared)
    {
        var credentials = new CredentialsConfig();
        foreach (var (name, entry) in declared)
            credentials.Installation[name] = entry;

        return new NotificationChannelResolver(credentials).Offered;
    }

    private static InstallationCredentialConfig Relay(bool notifies) =>
        new() { Type = "SmtpRelay", Url = "smtp://mail.acme.com", Mail = true, Notifications = notifies };

    // Why: an installation that keeps its notifications to Slack still sends invitations and resets through its relay;
    // offering email there would mail everybody the approvals they chose nothing about.
    [TestMethod]
    public void ARelaySendingMailAlone_OffersNoEmail_AndOneMarkedAsNotifying_Does()
    {
        Assert.DoesNotContain(NotificationChannel.Email, Offered(("mail", Relay(notifies: false))));
        Assert.Contains(NotificationChannel.Email, Offered(("mail", Relay(notifies: true))));
    }

    private static InstallationCredentialConfig Bot(bool notifies = true) =>
        new() { Type = "TeamsBot", Notifications = notifies, Secret = "client-secret" };

    // Why: a relay marked as notifying offers email, not Slack or Teams — each is its own credential's to offer.
    [TestMethod]
    public void EachChannel_IsOfferedByItsOwnCredential()
    {
        var offered = Offered(
            ("mail", Relay(notifies: true)),
            ("slack", new InstallationCredentialConfig { Type = "SlackApp", Notifications = true }),
            ("teams", Bot()));

        CollectionAssert.AreEquivalent(
            new[] { NotificationChannel.Email, NotificationChannel.Slack, NotificationChannel.Teams }, offered.ToArray());
        Assert.DoesNotContain(NotificationChannel.Slack, Offered(("mail", Relay(notifies: true))));
        Assert.DoesNotContain(NotificationChannel.Teams, Offered(("teams", Bot(notifies: false))));
    }

    // Why: two bots would leave every delivery choosing which speaks; and a bot posts itself, so it is no relay that
    // ought to be sending mail too.
    [TestMethod]
    public void OneTeamsBotPosts_AndItIsNoRelay()
    {
        var two = new CredentialsConfig { Installation = { ["teams"] = Bot(), ["other"] = Bot() } };
        var one = new CredentialsConfig { Installation = { ["teams"] = Bot() } };

        Assert.Contains("One Teams bot", Assert.ContainsSingle(two.Validate()));
        Assert.IsEmpty(one.Validate());
    }

    // Why: a mail catcher, or a relay that trusts the network it is on, has no password; requiring one refused to
    // start the very platform it was declared for. One with a login has one, and must be given it.
    [TestMethod]
    public void ARelayHoldsASecret_OnlyWithALogin()
    {
        var withoutLogin = new CredentialsConfig { Installation = { ["mailpit"] = Relay(notifies: true) } };
        var withLogin = new CredentialsConfig
        {
            Installation = { ["mail"] = new InstallationCredentialConfig { Type = "SmtpRelay", Url = "smtp://mail.acme.com", Username = "lembos", Mail = true } }
        };

        Assert.IsEmpty(withoutLogin.Validate());
        Assert.Contains("Credentials:Installation:mail:Secret", Assert.ContainsSingle(withLogin.Validate()));
    }
}
