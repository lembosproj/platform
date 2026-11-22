namespace Lembos.Mail;

/// <summary>
/// What a message is, in one or two words, when it is a warning or an error: "Plan approval", "Failed check".
/// </summary>
public sealed record MailFlag(string Text, MailSeverity Severity);

/// <summary>Drawn in the Portal's warning or error colour, so a message looks the way the inbox marks it.</summary>
public enum MailSeverity
{
    /// <summary>Something waits on the reader's decision.</summary>
    Warning,

    /// <summary>Something failed.</summary>
    Error
}
