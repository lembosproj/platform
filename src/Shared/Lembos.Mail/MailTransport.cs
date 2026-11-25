using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Lembos.Mail;

/// <summary>Hands one message to the relay.</summary>
/// <remarks>
/// MailKit rather than <c>System.Net.Mail</c>, whose client Microsoft no longer recommends and which cannot require
/// STARTTLS: it upgrades when asked and otherwise sends in clear text. A connection per message, because mail is sent
/// here rarely (an invitation, a notification). A pooled connection that a relay has quietly dropped would fail the
/// next message instead.
/// </remarks>
public static class MailTransport
{
    /// <summary>
    /// How long a relay has to answer each step before the attempt is given up. The caller then retries it.
    /// </summary>
    private const int TimeoutMilliseconds = 30_000;

    /// <exception cref="Exception">
    /// Whatever the relay or the network answered. Thrown rather than swallowed: a dropped message looks exactly like
    /// a mistyped address, and the two need very different responses.
    /// </exception>
    public static async Task SendAsync(
        MailRelay relay,
        MailSettings sender,
        string to,
        string subject,
        MimeEntity body,
        CancellationToken cancellationToken = default)
    {
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(sender.FromName, sender.FromAddress));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = body;

        using var client = await ConnectAsync(relay, cancellationToken);

        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }

    /// <summary>
    /// Connects with the relay's protection, and signs in when the relay has a login. It does everything that sending a
    /// message does, but sends nothing. A relay credential's check uses it (ADR018).
    /// </summary>
    /// <returns>
    /// Whether the relay offers a login at all, so a relay without one can be told apart from one that refuses it.
    /// </returns>
    /// <exception cref="MailRelayTimeoutException">The relay took longer than <paramref name="patience"/>.</exception>
    /// <remarks>
    /// The deadline is the probe's own because a caller's timeout says only "canceled". A handshake that waits on the
    /// certificate's revocation data, which a network policy blocked, read so in the AKS install test (finding 50), and
    /// nothing said which step had stopped. The wait is given up rather than cancelled: the certificate check that holds
    /// a handshake does not stop when asked.
    /// </remarks>
    public static async Task<bool> ProbeAsync(
        MailRelay relay,
        TimeSpan patience,
        CancellationToken cancellationToken = default)
    {
        var progress = new Progress();
        var connecting = ConnectAsync(relay, progress, cancellationToken);
        SmtpClient client;

        try
        {
            client = await connecting.WaitAsync(patience, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Disposed once it finishes, so the socket it holds is not left open, and its failure observed, as nobody waits.
            _ = connecting.ContinueWith(
                attempt =>
                {
                    if (attempt.IsCompletedSuccessfully)
                        attempt.Result.Dispose();
                    else
                        _ = attempt.Exception;
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            throw new MailRelayTimeoutException(progress.Stage, relay.Security, patience);
        }

        using (client)
        {
            var offersLogin = client.Capabilities.Contains(SmtpCapability.Authentication);

            await client.DisconnectAsync(quit: true, cancellationToken);
            return offersLogin;
        }
    }

    private static Task<SmtpClient> ConnectAsync(MailRelay relay, CancellationToken cancellationToken) =>
        ConnectAsync(relay, new Progress(), cancellationToken);

    // The socket is opened here rather than by MailKit, so that a relay that never accepts the connection can be told
    // apart from one whose greeting or handshake never finishes.
    private static async Task<SmtpClient> ConnectAsync(MailRelay relay, Progress progress, CancellationToken cancellationToken)
    {
        var client = new SmtpClient { Timeout = TimeoutMilliseconds };
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);

        try
        {
            progress.Stage = MailRelayStage.Connecting;
            await socket.ConnectAsync(relay.Host, relay.Port, cancellationToken);

            progress.Stage = MailRelayStage.Greeting;
            await client.ConnectAsync(socket, relay.Host, relay.Port, relay.Security, cancellationToken);

            if (relay.Username is { } username)
            {
                progress.Stage = MailRelayStage.SigningIn;
                await client.AuthenticateAsync(username, relay.Password ?? string.Empty, cancellationToken);
            }

            return client;
        }
        catch
        {
            // MailKit owns the socket once it is connected; before that, nothing else closes it.
            if (!client.IsConnected)
                socket.Dispose();

            client.Dispose();
            throw;
        }
    }

    private sealed class Progress
    {
        public volatile MailRelayStage Stage;
    }
}

/// <summary>How far a connection to a relay got.</summary>
public enum MailRelayStage
{
    /// <summary>Opening the TCP connection.</summary>
    Connecting,

    /// <summary>The relay's greeting, and the TLS handshake when the relay is reached over TLS.</summary>
    Greeting,

    /// <summary>The login.</summary>
    SigningIn
}

/// <summary>A relay that did not finish a stage of the connection in time.</summary>
public sealed class MailRelayTimeoutException(MailRelayStage stage, SecureSocketOptions security, TimeSpan patience)
    : TimeoutException(Describe(stage, security, patience))
{
    public MailRelayStage Stage { get; } = stage;

    private static string Describe(MailRelayStage stage, SecureSocketOptions security, TimeSpan patience)
    {
        var within = $"within {patience.TotalSeconds:0} seconds";

        return stage switch
        {
            MailRelayStage.Connecting => $"It did not accept a connection {within}.",
            MailRelayStage.Greeting when security is SecureSocketOptions.None => $"It did not greet the connection {within}.",
            // Checking the certificate fetches the issuer's revocation data over plain HTTP, which is easy to forget in
            // an egress rule. Blocked, it holds the handshake instead of failing it.
            MailRelayStage.Greeting =>
                $"Its TLS handshake did not finish {within}. Checking its certificate fetches the issuer's revocation " +
                "data over HTTP, on port 80: a network policy or firewall that blocks port 80 holds the handshake.",
            _ => $"It did not answer the login {within}."
        };
    }
}
