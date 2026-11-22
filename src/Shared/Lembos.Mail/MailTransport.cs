using MailKit;
using MailKit.Net.Smtp;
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
    public static async Task<bool> ProbeAsync(MailRelay relay, CancellationToken cancellationToken = default)
    {
        using var client = await ConnectAsync(relay, cancellationToken);
        var offersLogin = client.Capabilities.Contains(SmtpCapability.Authentication);

        await client.DisconnectAsync(quit: true, cancellationToken);
        return offersLogin;
    }

    private static async Task<SmtpClient> ConnectAsync(MailRelay relay, CancellationToken cancellationToken)
    {
        var client = new SmtpClient { Timeout = TimeoutMilliseconds };

        try
        {
            await client.ConnectAsync(relay.Host, relay.Port, relay.Security, cancellationToken);

            if (relay.Username is { } username)
                await client.AuthenticateAsync(username, relay.Password ?? string.Empty, cancellationToken);

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
