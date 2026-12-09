using System.Net;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Notifications;

/// <summary>Sends the account email Identity owes, as the Notifier.</summary>
internal sealed class AccountMailActivities(
    IHttpClientFactory httpClients,
    NotificationMail mail,
    ILogger<AccountMailActivities> logger)
{
    internal const string IdentityClientName = "identity-mail";

    /// <summary>Reads the message from Identity, sends it, and has Identity forget it.</summary>
    /// <returns>False when nothing was owed: it was sent already, by an attempt that did not hear back.</returns>
    [Activity(NotificationActivityNames.SendAccountMail)]
    public async Task<bool> SendAsync(Guid mailId)
    {
        var cancellationToken = ActivityExecutionContext.Current.CancellationToken;
        var identity = httpClients.CreateClient(IdentityClientName);

        using var response = await identity.GetAsync($"admin/mail/{mailId}", cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound)
            return false;

        if ((int)response.StatusCode is >= 400 and < 500)
        {
            // Refused rather than failed: a missing permission answers the same on every attempt.
            throw new ApplicationFailureException(
                $"Identity refused to hand over mail {mailId}: {(int)response.StatusCode}.", nonRetryable: true);
        }

        response.EnsureSuccessStatusCode();

        var owed = await response.Content.ReadFromJsonAsync<OwedMail>(cancellationToken)
                   ?? throw new InvalidOperationException($"Identity answered mail {mailId} with nothing.");

        using var body = MimeKit.MimeEntity.Load(new MemoryStream(Convert.FromBase64String(owed.Body)), cancellationToken);

        try
        {
            await mail.SendAsync(owed.To, owed.Subject, body, cancellationToken);
        }
        catch (ApplicationFailureException refused) when (refused.ErrorType is NotificationMail.Refused)
        {
            await ForgetAsync(identity, mailId, cancellationToken);
            throw;
        }

        await ForgetAsync(identity, mailId, cancellationToken);

        // By the mail's id, not the address or the link: Identity's log pairs the id with the user it was owed to.
        logger.LogInformation("Sent '{Subject}' for Identity as {MailId}.", owed.Subject, mailId);

        return true;
    }

    /// <remarks>After sending, a failure here is only logged. Identity's own pruning removes the row.</remarks>
    private async Task ForgetAsync(HttpClient identity, Guid mailId, CancellationToken cancellationToken)
    {
        try
        {
            using var forgotten = await identity.DeleteAsync($"admin/mail/{mailId}", cancellationToken);
            forgotten.EnsureSuccessStatusCode();
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogWarning(failure, "Identity could not be told mail {MailId} is sent; it keeps it until it prunes.", mailId);
        }
    }

    private sealed record OwedMail(string To, string Subject, string Body);
}
