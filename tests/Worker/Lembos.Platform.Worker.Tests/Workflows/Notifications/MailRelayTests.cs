using System.Net;
using System.Net.Sockets;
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

    // Why: a handshake held by a blocked revocation fetch read only "Operation canceled" once the caller gave up, and
    // nothing said that the relay had been reached and which step had stopped.
    [TestMethod]
    public async Task ARelayWhoseHandshakeNeverFinishes_IsGivenUp_SayingSo()
    {
        using var silent = Silent();

        var slow = await Assert.ThrowsExactlyAsync<MailRelayTimeoutException>(() => MailTransport.ProbeAsync(
            new MailRelay("127.0.0.1", silent.Port, SecureSocketOptions.SslOnConnect), TimeSpan.FromMilliseconds(300)));

        Assert.AreEqual(MailRelayStage.Greeting, slow.Stage);
        StringAssert.Contains(slow.Message, "TLS handshake");
        StringAssert.Contains(slow.Message, "port 80");
    }

    [TestMethod]
    public async Task APlainRelayThatNeverGreets_IsGivenUp_WithoutBlamingTls()
    {
        using var silent = Silent();

        var slow = await Assert.ThrowsExactlyAsync<MailRelayTimeoutException>(() => MailTransport.ProbeAsync(
            new MailRelay("127.0.0.1", silent.Port, SecureSocketOptions.None), TimeSpan.FromMilliseconds(300)));

        Assert.AreEqual(MailRelayStage.Greeting, slow.Stage);
        StringAssert.Contains(slow.Message, "did not greet");
    }

    // A relay that accepts the connection and never says anything.
    private static SilentRelay Silent()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new SilentRelay(listener);
    }

    private sealed class SilentRelay(TcpListener listener) : IDisposable
    {
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public void Dispose() => listener.Stop();
    }
}
