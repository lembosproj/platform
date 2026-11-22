using Lembos.Core.Execution;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Webhooks;

public static class WebhookActivityNames
{
    public const string ReadDelivery = "webhooks-read-delivery";
    public const string ReadVerification = "webhooks-read-verification";
    public const string Send = "webhooks-send";
    public const string RecordDelivery = "webhooks-record-delivery";
    public const string Connect = "webhooks-connect";
    public const string RecordVerificationFailure = "webhooks-record-verification-failure";
}

internal static class WebhookPolicy
{
    public static readonly ActivityOptions Call = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(5) }
    };

    /// <summary>
    /// An event is tried for about a day, backing off to an hour between attempts, as a notification is. An endpoint
    /// that is down for the night still receives it in the morning.
    /// </summary>
    public static readonly ActivityOptions Deliver = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        ScheduleToCloseTimeout = TimeSpan.FromDays(1),
        RetryPolicy = new RetryPolicy
        {
            InitialInterval = TimeSpan.FromSeconds(30),
            BackoffCoefficient = 2,
            MaximumInterval = TimeSpan.FromHours(1)
        }
    };

    /// <summary>
    /// The test event gets three attempts a few seconds apart, because somebody who has just added the webhook is
    /// waiting to see it connect.
    /// </summary>
    public static readonly ActivityOptions Verify = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy
        {
            InitialInterval = TimeSpan.FromSeconds(5),
            BackoffCoefficient = 2,
            MaximumAttempts = 3
        }
    };
}

/// <summary>Signs and sends one event owed to one webhook, and records what its endpoint answered (ADR020).</summary>
[Workflow]
public class DeliverWebhookWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(DeliverWebhookRequest request)
    {
        var owed = await Workflow.ExecuteActivityAsync(
            (WebhookActivities activities) => activities.ReadDeliveryAsync(request.DeliveryId),
            WebhookPolicy.Call);

        if (owed is null)
            return "nothing owed";

        int answered;

        try
        {
            answered = await Workflow.ExecuteActivityAsync(
                (WebhookActivities activities) => activities.SendAsync(owed),
                WebhookPolicy.Deliver);
        }
        catch (ActivityFailureException failure)
        {
            // Recorded rather than rethrown: the delivery log is what a person reads about, and a failed workflow is
            // only seen by whoever opens Temporal.
            var (statusCode, error) = WebhookSender.Unsent(failure);
            return await RecordAsync(request.DeliveryId, "Failed", statusCode, error);
        }

        return await RecordAsync(request.DeliveryId, "Sent", answered, null);
    }

    private static async Task<string> RecordAsync(Guid deliveryId, string outcome, int? statusCode, string? error)
    {
        await Workflow.ExecuteActivityAsync(
            (WebhookActivities activities) => activities.RecordDeliveryAsync(deliveryId, outcome, statusCode, error),
            WebhookPolicy.Call);

        return outcome;
    }
}

/// <summary>Sends a webhook its signed test event, and connects it when its endpoint accepts it (ADR020).</summary>
[Workflow]
public class VerifyWebhookWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(VerifyWebhookRequest request)
    {
        var test = await Workflow.ExecuteActivityAsync(
            (WebhookActivities activities) => activities.ReadVerificationAsync(request.WebhookId),
            WebhookPolicy.Call);

        if (test is null)
            return "nothing owed";

        try
        {
            await Workflow.ExecuteActivityAsync(
                (WebhookActivities activities) => activities.SendAsync(test),
                WebhookPolicy.Verify);
        }
        catch (ActivityFailureException failure)
        {
            var reason = WebhookSender.Unsent(failure).Error;

            await Workflow.ExecuteActivityAsync(
                (WebhookActivities activities) => activities.RecordVerificationFailureAsync(test.WebhookId, test.Url, reason),
                WebhookPolicy.Call);

            return "not connected";
        }

        await Workflow.ExecuteActivityAsync(
            (WebhookActivities activities) => activities.ConnectAsync(test.WebhookId, test.Url),
            WebhookPolicy.Call);

        return "connected";
    }
}
