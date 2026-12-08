using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Webhooks;

/// <summary>
/// Reads a webhook request from the Orchestrator, signs and sends it, and records what the endpoint answered.
/// </summary>
/// <remarks>A webhook's URL is never logged, because a receiver's URL often carries a secret in its path.</remarks>
internal sealed class WebhookActivities(
    IOrchestratorInternalClient orchestrator,
    WebhookSender sender,
    ILogger<WebhookActivities> logger)
{
    /// <returns>Null when nothing is owed: it was sent already, or it, or its webhook, is gone.</returns>
    [Activity(WebhookActivityNames.ReadDelivery)]
    public async Task<WebhookRequest?> ReadDeliveryAsync(Guid deliveryId)
    {
        var result = await orchestrator.GetWebhookDeliveryRequest.ExecuteAsync(
            deliveryId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return Owed(result.Data?.WebhookDeliveryRequest);
    }

    /// <returns>The test event under a new id, or null when the webhook is gone.</returns>
    [Activity(WebhookActivityNames.ReadVerification)]
    public async Task<WebhookRequest?> ReadVerificationAsync(Guid webhookId)
    {
        var result = await orchestrator.GetWebhookVerificationRequest.ExecuteAsync(
            webhookId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return Owed(result.Data?.WebhookVerificationRequest);
    }

    /// <returns>The 2xx status the endpoint answered with. The signing key is never returned: it stays here.</returns>
    [Activity(WebhookActivityNames.Send)]
    public async Task<int> SendAsync(WebhookRequest request)
    {
        var answered = await sender.SendAsync(request, ActivityExecutionContext.Current.CancellationToken);

        logger.LogInformation("Sent event {EventId} to webhook {WebhookId}, which answered {StatusCode}.",
            request.EventId, request.WebhookId, answered);

        return answered;
    }

    [Activity(WebhookActivityNames.RecordDelivery)]
    public async Task RecordDeliveryAsync(Guid deliveryId, string outcome, int? statusCode, string? error)
    {
        var result = await orchestrator.RecordWebhookDelivery.ExecuteAsync(
            new RecordWebhookDeliveryInput { Id = deliveryId, Outcome = outcome, StatusCode = statusCode, Error = error },
            ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.RecordWebhookDelivery);
    }

    [Activity(WebhookActivityNames.Connect)]
    public async Task ConnectAsync(Guid webhookId, string url)
    {
        var result = await orchestrator.ConnectWebhook.ExecuteAsync(
            webhookId, url, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.ConnectWebhook);
    }

    [Activity(WebhookActivityNames.RecordVerificationFailure)]
    public async Task RecordVerificationFailureAsync(Guid webhookId, string url, string reason)
    {
        var result = await orchestrator.RecordWebhookVerificationFailure.ExecuteAsync(
            webhookId, url, reason, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.RecordWebhookVerificationFailure);
    }

    private static WebhookRequest? Owed(IWebhookRequestFields? owed) =>
        owed is null ? null : new WebhookRequest(owed.WebhookId, owed.Url, owed.EventId, owed.Body);
}
