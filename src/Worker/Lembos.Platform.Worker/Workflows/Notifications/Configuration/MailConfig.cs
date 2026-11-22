using Lembos.Core.Configuration;
using Lembos.Mail;
using MimeKit;

namespace Lembos.Platform.Worker.Workflows.Notifications.Configuration;

/// <summary>Who all the platform's mail comes from: notifications and Identity's account mail (ADR019).</summary>
public sealed class MailConfig : MailSettings, IValidatableConfig
{
    public const string SectionName = "Mail";

    public IEnumerable<string> Validate()
    {
        // MimeKit takes a bare local part as an address; a message from one would be refused, or worse, routed locally.
        if (!MailboxAddress.TryParse(FromAddress, out var from) || !from.Address.Contains('@'))
            yield return $"{SectionName}:FromAddress is '{FromAddress}'. Expected an email address, such as no-reply@acme.com.";
    }
}
