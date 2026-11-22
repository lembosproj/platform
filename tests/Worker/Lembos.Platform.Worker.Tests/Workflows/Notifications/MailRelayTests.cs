using Lembos.Core.Infrastructure;
using Lembos.Mail;
using Lembos.Platform.Worker.Workflows.Notifications.Configuration;
using MailKit.Security;

namespace Lembos.Platform.Worker.Tests.Workflows.Notifications;

/// <summary>
/// How the Worker reaches the relay everything the platform mails goes through, as the broker issues it (ADR019).
/// </summary>
/// <remarks>
/// Invitations and password resets carry a link that is a bearer credential, so the hop is encrypted unless the relay
/// credential says otherwise; a login over a hop that is not is refused where the credential is declared.
/// </remarks>
[TestClass]
public class MailRelayTests
{
    // Why: System.Net.Mail upgraded only when asked and otherwise sent in clear. A relay that does not offer
    // STARTTLS must be a failed send, not a reset link read by whoever is on the path.
    [TestMethod]
    public void ByDefault_TheRelayIsReachedOverStartTls_OnTheSubmissionPort() =>
        Assert.AreEqual(new MailRelay("relay.example.org", 587, SecureSocketOptions.StartTls),
            MailRelay.At("smtp://relay.example.org", MailSecurity.StartTls));

    [TestMethod]
    public void AnSmtpsAddress_IsTlsFromTheFirstByte_WhateverElseIsSaid() =>
        Assert.AreEqual(new MailRelay("relay.example.org", 465, SecureSocketOptions.SslOnConnect),
            MailRelay.At("smtps://relay.example.org", MailSecurity.None));

    // Why: MailPit under the app host speaks neither STARTTLS nor TLS; a development machine must still send.
    [TestMethod]
    public void NoneIsPlain_ForAMailCatcher() =>
        Assert.AreEqual(new MailRelay("localhost", 1025, SecureSocketOptions.None),
            MailRelay.At("smtp://localhost:1025", MailSecurity.None));

    // Why: a relay is logged where a send fails; its password must not be in that line.
    [TestMethod]
    public void ARelayWritten_NamesItsLogin_NeverItsPassword()
    {
        var written = MailRelay.At("smtp://relay.example.org", MailSecurity.StartTls, "lembos", "hunter2").ToString();

        Assert.Contains("lembos", written);
        Assert.DoesNotContain("hunter2", written);
    }

    [TestMethod]
    public void AnAddressThatIsNotARelays_IsRefused() =>
        Assert.ThrowsExactly<InvalidOperationException>(() => MailRelay.At("https://relay.example.org", MailSecurity.StartTls));

    [TestMethod]
    public void AFromAddressThatIsNotOne_IsRefused_NamingTheKey() =>
        Assert.Contains("Mail:FromAddress", Assert.ContainsSingle(new MailConfig { FromAddress = "nobody" }.Validate()));
}
