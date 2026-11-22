namespace Lembos.Mail;

/// <summary>Who mail comes from.</summary>
/// <remarks>
/// A setting of the platform, not of its relay. The relay is a credential that the Orchestrator's broker issues
/// (ADR019), and the platform decides the address a message is from, whichever relay carries it.
/// </remarks>
public class MailSettings
{
    public string FromAddress { get; set; } = "no-reply@lembos.local";

    public string FromName { get; set; } = "Lembos";
}
