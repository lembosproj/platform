using System.Net;
using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Mail;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Account email (an invitation, an address confirmation, a password reset), written here and owed to the Worker,
/// which sends it.
/// </summary>
/// <remarks>
/// This server holds no relay: the Worker's Notifier sends everything the platform mails. The finished message is
/// stored with the trigger that has it sent, in one commit (ADR007), so a reset asked for is never lost. The link in it
/// is a credential, so the body is protected at rest, and the workflow gets only the message's id.
/// </remarks>
internal sealed class AccountMail(
    ApplicationDbContext database,
    IWorkflowTriggerWriter triggers,
    IDataProtectionProvider protection,
    ILogger<AccountMail> logger) : IEmailSender<ApplicationUser>
{
    private const string Purpose = "Lembos.Identity.AccountMail";

    /// <summary>How long a message is kept unsent: the day a link Identity issues stays valid.</summary>
    internal static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    // ASP.NET Identity hands a link already HTML-encoded, for a sender that writes it into HTML as it is; the template
    // encodes for HTML itself and keeps the text part as the link, so it is decoded once here. Encoded twice, the
    // browser is left with "&amp;token=" and the link opens nothing.

    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        OweAsync(user, email, "Confirm your email", MailTemplate.Action(
            heading: $"Hello, {user.DisplayName}",
            preheader: "Confirm your email address for your Lembos account.",
            body: "Confirm this is your email address, so your account can use it.",
            actionUrl: WebUtility.HtmlDecode(confirmationLink),
            actionLabel: "Confirm my email",
            footnote: "If you did not ask to use this address, you can ignore this message."));

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        OweAsync(user, email, "Reset your password", MailTemplate.Action(
            heading: $"Hello, {user.DisplayName}",
            preheader: "Choose a new password for your Lembos account.",
            body: "Use the button below to choose a new password. The link can only be used once.",
            actionUrl: WebUtility.HtmlDecode(resetLink),
            actionLabel: "Reset my password",
            footnote: "If you did not ask to reset your password, you can ignore this message — your current "
                      + "password still works."));

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        OweAsync(user, email, "Reset your password", MailTemplate.Code(
            heading: $"Hello, {user.DisplayName}",
            preheader: "Your Lembos password reset code.",
            lead: "Your password reset code is",
            code: resetCode,
            footnote: "If you did not ask to reset your password, you can ignore this message — your current "
                      + "password still works."));

    /// <summary>
    /// The link an invited person accepts with, which also confirms their address; given as it is, not encoded.
    /// </summary>
    /// <remarks>
    /// Its own message rather than a confirmation's: somebody who has never heard of the platform is being asked in,
    /// not asked to confirm an address they gave.
    /// </remarks>
    public Task SendInvitationAsync(ApplicationUser user, string acceptLink) =>
        OweAsync(user, user.Email!, "You're invited to Lembos", MailTemplate.Action(
            heading: $"Welcome, {user.DisplayName}",
            preheader: "You have been invited to Lembos. Accept to set up your account.",
            body: "You have been invited to Lembos. Accept the invitation to set up your account and sign in.",
            actionUrl: acceptLink,
            actionLabel: "Accept the invitation",
            footnote: "If you were not expecting this, you can ignore this message."));

    /// <summary>The finished body of a stored message, as it is handed to the relay.</summary>
    public static byte[] Body(IDataProtectionProvider protection, OutgoingMail mail) =>
        protection.CreateProtector(Purpose).Unprotect(Convert.FromBase64String(mail.ProtectedBody));

    private async Task OweAsync(ApplicationUser user, string to, string subject, MimeEntity body)
    {
        // Pruned here rather than on a schedule of its own: a message is owed rarely, and one left behind — sent while
        // Identity could not be told, or never sent at all — holds a link nothing should keep.
        var expired = DateTime.UtcNow - Kept;
        await database.OutgoingMail.Where(row => row.CreatedAt < expired).ExecuteDeleteAsync();

        using var written = new MemoryStream();
        await body.WriteToAsync(written);

        var mail = new OutgoingMail
        {
            Id = Guid.CreateVersion7(),
            To = to,
            Subject = subject,
            ProtectedBody = Convert.ToBase64String(protection.CreateProtector(Purpose).Protect(written.ToArray())),
            CreatedAt = DateTime.UtcNow
        };

        database.OutgoingMail.Add(mail);
        triggers.Enqueue(WorkflowTrigger.Create(
            partitionKey: $"mail-{mail.Id}",
            workflowType: PlatformWorkflows.SendAccountMail,
            workflowIdPrefix: "account-mail",
            taskQueue: PlatformWorkflows.NotificationsQueue,
            argument: new AccountMailRequest(mail.Id)));

        await database.SaveChangesAsync();

        // Neither the address nor the link is logged: the address is the person's, kept on the mail it is sent with,
        // and the link is a bearer credential. The user's id says whose it is.
        logger.LogInformation("Owed '{Subject}' to user {UserId} as {MailId}.", subject, user.Id, mail.Id);
    }
}
