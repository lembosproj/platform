using Lembos.Core.Infrastructure;
using Lembos.Mail;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using MailKit.Net.Smtp;
using MimeKit;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>Hands the platform's mail to its relay (ADR019).</summary>
internal sealed class NotificationMail(IMailRelays relays, MailSettings sender, string portalUrl)
{
    /// <summary>The error type of a message no attempt will send, as opposed to a relay that is not there.</summary>
    public const string Refused = "MailRefused";

    public string PortalUrl { get; } = portalUrl;

    public async Task SendAsync(string to, string subject, MimeEntity body, CancellationToken cancellationToken)
    {
        var relay = await relays.RelayAsync(cancellationToken);

        try
        {
            await MailTransport.SendAsync(relay, sender, to, subject, body, cancellationToken);
        }
        catch (ParseException)
        {
            throw new ApplicationFailureException($"'{to}' is not an email address.", errorType: Refused, nonRetryable: true);
        }
        catch (SmtpCommandException refused) when ((int)refused.StatusCode >= 500)
        {
            // A permanent refusal — the mailbox does not exist, the relay will not take it from this sender — is
            // answered the same way on every attempt.
            throw new ApplicationFailureException(
                $"The mail relay refused it: {refused.Message}", errorType: Refused, nonRetryable: true);
        }
    }
}

/// <summary>The mail relay, from the Orchestrator's broker, for one message (ADR018).</summary>
internal interface IMailRelays
{
    /// <exception cref="ApplicationFailureException">No relay is named for the platform's mail.</exception>
    Task<MailRelay> RelayAsync(CancellationToken ct);
}

internal sealed class MailRelays(IOrchestratorInternalClient orchestrator) : IMailRelays
{
    /// <summary>
    /// The error type of a message with no relay. A deployment can fix that, so what is owed is kept.
    /// </summary>
    public const string Missing = "MailRelayMissing";

    public async Task<MailRelay> RelayAsync(CancellationToken ct)
    {
        var issued = await orchestrator.IssueMailRelay.ExecuteAsync(ct);

        if (issued.Refusals(data => data.IssueMailRelay) is { Count: > 0 } errors)
            throw new ApplicationFailureException(errors[0].Message, errorType: Missing, nonRetryable: true);

        return issued.Data?.IssueMailRelay.MailRelayAccess is { Url: { } url } access
            ? MailRelay.At(
                url,
                Enum.TryParse<MailSecurity>(access.Security, out var security) ? security : MailSecurity.StartTls,
                access.Username,
                access.Password)
            : throw new ApplicationFailureException("The broker issued no mail relay.", errorType: Missing, nonRetryable: true);
    }
}
