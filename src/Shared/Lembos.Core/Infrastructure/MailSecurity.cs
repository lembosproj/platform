namespace Lembos.Core.Infrastructure;

/// <summary>How the hop to the mail relay is protected (ADR019).</summary>
/// <remarks>
/// Every message carries a link that opens what it names, so the hop is encrypted unless the relay is a mail catcher
/// beside the platform, and a login is never sent over an unencrypted hop.
/// </remarks>
public enum MailSecurity
{
    /// <summary>
    /// Upgraded before anything is sent, and refused when the relay cannot upgrade. Usually port 587.
    /// </summary>
    StartTls = 1,

    /// <summary>Encrypted from the first byte: an <c>smtps://</c> relay, usually on port 465.</summary>
    Tls = 2,

    /// <summary>In clear, for a mail catcher on the same network. Never with a login.</summary>
    None = 3
}
