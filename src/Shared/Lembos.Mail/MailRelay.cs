using Lembos.Core.Infrastructure;
using MailKit.Security;

namespace Lembos.Mail;

/// <summary>Where mail is handed over, how the hop to it is protected, and the login it asks for, if any.</summary>
/// <remarks>
/// Built for one message, or one check, from the relay credential that the Orchestrator's broker issues (ADR019). So
/// the login is held no longer than that, and rotating it needs a change to the installation's configuration only.
/// </remarks>
public sealed record MailRelay(
    string Host,
    int Port,
    SecureSocketOptions Security,
    string? Username = null,
    string? Password = null)
{
    /// <summary>The relay at <paramref name="url"/>, reached as <paramref name="security"/> says.</summary>
    /// <remarks>
    /// <c>smtps://</c> is TLS from the first byte whatever <paramref name="security"/> says, because that is what the
    /// scheme means. When the address names no port, the port follows the protection: 587 for STARTTLS, 465 for TLS,
    /// and 25 only with no protection. Most networks block port 25 outbound, and most relays offer no login on it.
    /// </remarks>
    /// <param name="url"><c>smtp://host:port</c>, or <c>smtps://host:port</c>.</param>
    public static MailRelay At(string url, MailSecurity security, string? username = null, string? password = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("smtp" or "smtps"))
            throw new InvalidOperationException($"'{url}' is not a mail relay's address: smtp://host:port, or smtps://.");

        var protection = uri.Scheme is "smtps"
            ? SecureSocketOptions.SslOnConnect
            : security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.None => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls
            };

        var port = uri.Port is > 0
            ? uri.Port
            : protection switch
            {
                SecureSocketOptions.SslOnConnect => 465,
                SecureSocketOptions.StartTls => 587,
                _ => 25
            };

        return new MailRelay(uri.Host, port, protection, string.IsNullOrWhiteSpace(username) ? null : username, password);
    }

    /// <summary>Where it is and how it is reached — never the password a record would print with the rest.</summary>
    public override string ToString() => $"{Host}:{Port} ({Security}{(Username is null ? "" : $", as {Username}")})";
}
