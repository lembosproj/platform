using System.Text.Json.Serialization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Notifications;

public static class NotificationActivityNames
{
    public const string ReadDelivery = "notifications-read-delivery";
    public const string SendEmail = "notifications-send-email";
    public const string RecordDelivery = "notifications-record-delivery";
    public const string SendDestinationCode = "notifications-send-destination-code";
    public const string SendSlack = "notifications-send-slack";
    public const string SettleSlack = "notifications-settle-slack";
    public const string SendTeams = "notifications-send-teams";
    public const string SettleTeams = "notifications-settle-teams";
    public const string RecordCodePost = "notifications-record-code-post";
    public const string SettleCodePost = "notifications-settle-code-post";
    public const string SendAccountMail = "notifications-send-account-mail";
}

/// <summary>One delivery as the Orchestrator renders it: what it says, where it goes, and whether to send it.</summary>
/// <param name="To">Where it goes; none when the account it is for has no address to send to.</param>
/// <param name="Status"><c>Pending</c>, <c>Sent</c>, <c>Failed</c> or <c>Skipped</c>.</param>
/// <param name="SkipReason">Why nothing is to be sent — its recipient is no longer active.</param>
/// <param name="Label">Its topic in a word or two: <c>Plan approval</c>, <c>Failed check</c>.</param>
/// <param name="Severity"><c>Warning</c> for what waits on a decision, <c>Error</c> for what failed.</param>
/// <param name="Settlement">How its question was answered, once it was.</param>
/// <param name="Post">Where Slack or Teams holds what was posted, for its answer to edit.</param>
/// <param name="SettlementSeverity">How the answer went: <c>Success</c>, <c>Error</c> or <c>Normal</c>.</param>
public sealed record OwedDelivery(
    Guid Id,
    SendTo? To,
    string Title,
    string Summary,
    string LinkPath,
    string Status,
    string? SkipReason,
    string SentBecause,
    string Label,
    string Severity,
    string? Settlement = null,
    ChatPost? Post = null,
    string? SettlementSeverity = null);

/// <summary>Where a message goes, with a record per way of sending, so nothing reads an id's shape (ADR019).</summary>
[JsonPolymorphic]
[JsonDerivedType(typeof(MailTo), "Mail")]
[JsonDerivedType(typeof(SlackTo), "Slack")]
[JsonDerivedType(typeof(TeamsPersonTo), "TeamsPerson")]
[JsonDerivedType(typeof(TeamsChannelTo), "TeamsChannel")]
public abstract record SendTo;

public sealed record MailTo(string Address) : SendTo;

/// <param name="Conversation">A channel's id, or a member's, which Slack writes to as a direct message.</param>
public sealed record SlackTo(string Conversation) : SendTo;

/// <param name="ObjectId">Their Microsoft Entra object id: the bot writes in its chat with them.</param>
public sealed record TeamsPersonTo(string ObjectId) : SendTo;

/// <param name="ChannelId">The channel's thread id: the bot starts a thread there.</param>
public sealed record TeamsChannelTo(string ChannelId) : SendTo;

/// <summary>A connection code sent, or no longer owed, and where Slack or Teams holds its post.</summary>
public sealed record SentCode(bool Owed, ChatPost? Post = null);

/// <summary>How sending a delivery went, with where its post is when it went to Slack or Teams.</summary>
/// <param name="Outcome"><c>Sent</c>, <c>Failed</c> or <c>Skipped</c>.</param>
public sealed record DeliveryRecord(Guid DeliveryId, string Outcome, string? Reason = null, ChatPost? Post = null);

public sealed record CodePost(Guid DestinationId, ChatPost Post);

internal static class NotificationPolicy
{
    public static readonly ActivityOptions Read = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(5) }
    };

    /// <summary>
    /// Tried for about a day, so a relay that is down for the night still delivers in the morning. A message a day late
    /// is reported as failed rather than arriving as news.
    /// </summary>
    public static readonly ActivityOptions Send = new()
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
}

/// <summary>Sends one delivery and records how it went (ADR019).</summary>
[Workflow]
public class DeliverNotificationWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(DeliverNotificationRequest request)
    {
        var delivery = await Workflow.ExecuteActivityAsync(
            (NotificationActivities activities) => activities.ReadDeliveryAsync(request.DeliveryId),
            NotificationPolicy.Read);

        if (delivery is null or { Status: "Sent" or "Skipped" })
            return "nothing owed";

        if (delivery.SkipReason is { } skipped)
            return await RecordAsync(new DeliveryRecord(delivery.Id, "Skipped", skipped));

        if (delivery.To is null)
            return await RecordAsync(new DeliveryRecord(delivery.Id, "Failed", "There is no address to send it to."));

        ChatPost? post = null;

        try
        {
            switch (delivery.To)
            {
                case SlackTo:
                    post = await Workflow.ExecuteActivityAsync(
                        (NotificationActivities activities) => activities.SendSlackAsync(delivery),
                        NotificationPolicy.Send);
                    break;
                case TeamsPersonTo or TeamsChannelTo:
                    post = await Workflow.ExecuteActivityAsync(
                        (NotificationActivities activities) => activities.SendTeamsAsync(delivery),
                        NotificationPolicy.Send);
                    break;
                default:
                    await Workflow.ExecuteActivityAsync(
                        (NotificationActivities activities) => activities.SendEmailAsync(delivery),
                        NotificationPolicy.Send);
                    break;
            }
        }
        catch (ActivityFailureException failure)
        {
            // Recorded rather than rethrown: the delivery is what a person reads about, and a failed workflow is
            // only seen by whoever opens Temporal.
            return await RecordAsync(new DeliveryRecord(delivery.Id, "Failed", (failure.InnerException ?? failure).Message));
        }

        return await RecordAsync(new DeliveryRecord(delivery.Id, "Sent", Post: post));
    }

    private static async Task<string> RecordAsync(DeliveryRecord record)
    {
        await Workflow.ExecuteActivityAsync(
            (NotificationActivities activities) => activities.RecordDeliveryAsync(record),
            NotificationPolicy.Read);

        return record.Outcome;
    }
}

/// <summary>Edits a posted notification to say how its question was answered (ADR019).</summary>
/// <remarks>
/// Reads the delivery again rather than carrying the answer, so the post shows the latest answer. An edit that fails,
/// such as one whose channel was deleted, is only logged: the inbox is the record, and the edit is extra.
/// </remarks>
[Workflow]
public class SettleNotificationDeliveryWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(SettleNotificationDeliveryRequest request)
    {
        var delivery = await Workflow.ExecuteActivityAsync(
            (NotificationActivities activities) => activities.ReadDeliveryAsync(request.DeliveryId),
            NotificationPolicy.Read);

        if (delivery is not { Settlement: not null, Post: { } post })
            return "nothing to edit";

        try
        {
            if (post is TeamsPost)
            {
                await Workflow.ExecuteActivityAsync(
                    (NotificationActivities activities) => activities.SettleTeamsAsync(delivery),
                    NotificationPolicy.Send);
            }
            else
            {
                await Workflow.ExecuteActivityAsync(
                    (NotificationActivities activities) => activities.SettleSlackAsync(delivery),
                    NotificationPolicy.Send);
            }
        }
        catch (ActivityFailureException failure)
        {
            Workflow.Logger.LogWarning("The post for delivery {DeliveryId} could not be edited: {Reason}",
                delivery.Id, (failure.InnerException ?? failure).Message);
            return "not edited";
        }

        return "edited";
    }
}

/// <summary>Sends a new destination the code that connects it (ADR019).</summary>
/// <remarks>
/// One activity issues the code and sends it, so the plain code never reaches this workflow's history. A retried
/// attempt issues a new code, and only the latest works.
/// </remarks>
[Workflow]
public class ConnectNotificationDestinationWorkflow
{
    [WorkflowRun]
    public async Task<bool> RunAsync(ConnectNotificationDestinationRequest request)
    {
        var sent = await Workflow.ExecuteActivityAsync(
            (NotificationActivities activities) => activities.SendDestinationCodeAsync(request.DestinationId),
            NotificationPolicy.Send);

        if (sent.Post is { } post)
        {
            await Workflow.ExecuteActivityAsync(
                (NotificationActivities activities) => activities.RecordCodePostAsync(new CodePost(request.DestinationId, post)),
                NotificationPolicy.Read);
        }

        return sent.Owed;
    }
}

/// <summary>Edits a posted connection code to say it connected its destination or was replaced (ADR019).</summary>
/// <remarks>
/// Carries where the post is rather than reading it again, because the post's answer never changes. An edit that fails
/// is only logged: the destination's state is the record, and the edit is extra.
/// </remarks>
[Workflow]
public class SettleNotificationDestinationCodeWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(SettleNotificationDestinationCodeRequest request)
    {
        try
        {
            await Workflow.ExecuteActivityAsync(
                (NotificationActivities activities) => activities.SettleCodePostAsync(request),
                NotificationPolicy.Send);
        }
        catch (ActivityFailureException failure)
        {
            Workflow.Logger.LogWarning("The code posted for destination {DestinationId} could not be edited: {Reason}",
                request.DestinationId, (failure.InnerException ?? failure).Message);
            return "not edited";
        }

        return "edited";
    }
}

/// <summary>Sends one account message Identity owes, such as a reset, and has Identity forget it.</summary>
/// <remarks>One activity, so the message's link is never an activity's result in workflow history (ADR019).</remarks>
[Workflow]
public class SendAccountMailWorkflow
{
    [WorkflowRun]
    public async Task<bool> RunAsync(AccountMailRequest request) =>
        await Workflow.ExecuteActivityAsync(
            (AccountMailActivities activities) => activities.SendAsync(request.MailId),
            NotificationPolicy.Send);
}
