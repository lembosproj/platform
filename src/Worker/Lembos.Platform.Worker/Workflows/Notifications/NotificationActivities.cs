using Lembos.Core.Execution;
using Lembos.Mail;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using MimeKit;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Notifications;

/// <summary>The steps of a delivery: read it from the Orchestrator, send it, record how it went (ADR019).</summary>
internal sealed class NotificationActivities(
    IOrchestratorInternalClient orchestrator,
    NotificationMail mail,
    SlackPoster slack,
    TeamsPoster teams,
    ILogger<NotificationActivities> logger)
{
    [Activity(NotificationActivityNames.ReadDelivery)]
    public async Task<OwedDelivery?> ReadDeliveryAsync(Guid deliveryId)
    {
        var result = await orchestrator.GetNotificationDelivery.ExecuteAsync(
            deliveryId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        if (result.Data?.NotificationDelivery is not { } delivery)
            return null;

        var to = SendToOf(delivery.To);

        return new OwedDelivery(
            delivery.Id,
            to,
            delivery.Title,
            delivery.Summary,
            delivery.LinkPath,
            delivery.Status,
            delivery.SkipReason,
            delivery.SentBecause,
            delivery.Label,
            delivery.Severity,
            delivery.Settlement,
            PostOf(to, delivery.PostedIn, delivery.PostedAs),
            delivery.SettlementSeverity);
    }

    /// <summary>Posts it in Slack, in a channel or to a person, as answered if it already is.</summary>
    /// <returns>Where it was posted, so its answer can edit it.</returns>
    [Activity(NotificationActivityNames.SendSlack)]
    public async Task<SlackPost> SendSlackAsync(OwedDelivery delivery)
    {
        var to = Expected<SlackTo>(delivery.To);
        var post = await slack.PostAsync(
            to.Conversation, SlackMessages.Notification(delivery, Link(delivery.LinkPath)),
            ActivityExecutionContext.Current.CancellationToken);

        logger.LogInformation("Posted notification delivery {DeliveryId} to Slack {Channel}.", delivery.Id, to.Conversation);
        return post;
    }

    /// <summary>Edits its post to say how its question was answered.</summary>
    [Activity(NotificationActivityNames.SettleSlack)]
    public async Task SettleSlackAsync(OwedDelivery delivery) =>
        await slack.UpdateAsync(
            Expected<SlackPost>(delivery.Post), SlackMessages.Notification(delivery, Link(delivery.LinkPath)),
            ActivityExecutionContext.Current.CancellationToken);

    /// <summary>Posts it in Teams, in a channel's thread or a person's chat, as answered if it already is.</summary>
    /// <returns>Where it was posted, so its answer can edit it.</returns>
    [Activity(NotificationActivityNames.SendTeams)]
    public async Task<TeamsPost> SendTeamsAsync(OwedDelivery delivery)
    {
        var message = TeamsMessages.Notification(delivery, Link(delivery.LinkPath));
        var ct = ActivityExecutionContext.Current.CancellationToken;

        var post = delivery.To switch
        {
            TeamsPersonTo person => await teams.PostToPersonAsync(person.ObjectId, message, ct),
            _ => await teams.PostInChannelAsync(Expected<TeamsChannelTo>(delivery.To).ChannelId, message, ct)
        };

        logger.LogInformation("Posted notification delivery {DeliveryId} to Teams.", delivery.Id);
        return post;
    }

    /// <summary>Edits its post to say how its question was answered.</summary>
    [Activity(NotificationActivityNames.SettleTeams)]
    public async Task SettleTeamsAsync(OwedDelivery delivery) =>
        await teams.UpdateAsync(
            Expected<TeamsPost>(delivery.Post), TeamsMessages.Notification(delivery, Link(delivery.LinkPath)),
            ActivityExecutionContext.Current.CancellationToken);

    [Activity(NotificationActivityNames.SendEmail)]
    public async Task SendEmailAsync(OwedDelivery delivery)
    {
        var to = Expected<MailTo>(delivery.To);
        await SendAsync(to.Address, delivery.Title, NotificationMail(delivery, Link(delivery.LinkPath)));

        // By the delivery's id, which says whose it is, not by the person's address.
        logger.LogInformation("Sent notification delivery {DeliveryId}.", delivery.Id);
    }

    [Activity(NotificationActivityNames.RecordDelivery)]
    public async Task RecordDeliveryAsync(DeliveryRecord record)
    {
        var result = await orchestrator.RecordNotificationDelivery.ExecuteAsync(
            record.DeliveryId, record.Outcome, record.Reason, record.Post?.In, record.Post?.As,
            ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.RecordNotificationDelivery);
    }

    /// <returns>Not owed when the destination connected or was removed meanwhile; and where a chat holds it.</returns>
    [Activity(NotificationActivityNames.SendDestinationCode)]
    public async Task<SentCode> SendDestinationCodeAsync(Guid destinationId)
    {
        var result = await orchestrator.IssueNotificationDestinationCode.ExecuteAsync(
            destinationId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.IssueNotificationDestinationCode);

        if (result.Data?.IssueNotificationDestinationCode.NotificationDestinationCode is not { } issued)
            return new SentCode(Owed: false);

        var ct = ActivityExecutionContext.Current.CancellationToken;
        ChatPost? post = SendToOf(issued.To) switch
        {
            SlackTo slackTo => await slack.PostAsync(slackTo.Conversation, SlackMessages.Code(issued.Code, issued.GroupName), ct),
            TeamsPersonTo person => await teams.PostToPersonAsync(
                person.ObjectId, TeamsMessages.Code(issued.Code, issued.GroupName), ct),
            TeamsChannelTo channel => await teams.PostInChannelAsync(
                channel.ChannelId, TeamsMessages.Code(issued.Code, issued.GroupName), ct),
            _ => null
        };

        if (post is not null)
        {
            logger.LogInformation("Posted a connection code for destination {DestinationId} in {Conversation}.",
                destinationId, post.In);
            return new SentCode(Owed: true, post);
        }

        var mailTo = Expected<MailTo>(SendToOf(issued.To));
        await SendAsync(mailTo.Address, "Your Lembos connection code", MailTemplate.Code(
            heading: "Connect this address",
            preheader: $"Enter this code in Lembos to send {issued.GroupName}'s notifications here.",
            lead: $"Enter this code where this address was added to {issued.GroupName}'s notification settings:",
            code: issued.Code,
            footnote: "The code works for a day. Nothing is sent here until it is entered — if you do not know why "
                      + "you received it, you can ignore this message."));

        // By the destination's id, not the address or the code.
        logger.LogInformation("Sent a connection code for destination {DestinationId}.", destinationId);

        return new SentCode(Owed: true);
    }

    [Activity(NotificationActivityNames.RecordCodePost)]
    public async Task RecordCodePostAsync(CodePost codePost)
    {
        var result = await orchestrator.RecordNotificationDestinationCodePost.ExecuteAsync(
            codePost.DestinationId, codePost.Post.In, codePost.Post.As, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors(data => data.RecordNotificationDestinationCodePost);
    }

    /// <summary>Edits a posted code to say it connected its destination, or that a newer one replaced it.</summary>
    [Activity(NotificationActivityNames.SettleCodePost)]
    public async Task SettleCodePostAsync(SettleNotificationDestinationCodeRequest request)
    {
        var forGroup = request.OwnerType == "Group";

        if (request.Channel == "Teams")
        {
            await teams.UpdateAsync(
                new TeamsPost(request.PostedIn, request.PostedAs), TeamsMessages.CodeSettled(forGroup, request.Connected),
                ActivityExecutionContext.Current.CancellationToken);
            return;
        }

        await slack.UpdateAsync(
            new SlackPost(request.PostedIn, request.PostedAs), SlackMessages.CodeSettled(forGroup, request.Connected),
            ActivityExecutionContext.Current.CancellationToken);
    }

    /// <summary>A delivery as mail, flagged as a warning or an error, as the inbox marks it.</summary>
    /// <remarks>The preheader leads with the flag, so a mail client's list says what it is before it opens.</remarks>
    internal static MimeEntity NotificationMail(OwedDelivery delivery, string link) =>
        MailTemplate.Action(
            heading: delivery.Title,
            preheader: $"{delivery.Label} · {delivery.Summary}",
            body: delivery.Summary,
            actionUrl: link,
            actionLabel: "Open in Lembos",
            footnote: delivery.SentBecause,
            flag: new MailFlag(delivery.Label, delivery.Severity == "Warning" ? MailSeverity.Warning : MailSeverity.Error));

    /// <summary>Where the Orchestrator says a message goes, as the channel that sends it reads it.</summary>
    /// <returns>None for an account's email with no address (no longer active), or for an unknown type.</returns>
    internal static SendTo? SendToOf(ISendToFields to) => to switch
    {
        ISendToAccountEmail { Address: { } address } => new MailTo(address),
        ISendToEmail email => new MailTo(email.Email),
        ISendToSlackMember member => new SlackTo(member.MemberId),
        ISendToSlackChannel channel => new SlackTo(channel.ChannelId),
        ISendToTeamsUser user => new TeamsPersonTo(user.ObjectId),
        ISendToTeamsChannel channel => new TeamsChannelTo(channel.ChannelId),
        _ => null
    };

    /// <summary>What Slack or Teams holds, as the channel the delivery went to names it.</summary>
    internal static ChatPost? PostOf(SendTo? to, string? postedIn, string? postedAs) =>
        postedIn is null || postedAs is null ? null
        : to switch
        {
            SlackTo => new SlackPost(postedIn, postedAs),
            TeamsPersonTo or TeamsChannelTo => new TeamsPost(postedIn, postedAs),
            _ => null
        };

    /// <summary>What the workflow chose this activity for. Anything else is a mistake that no retry will fix.</summary>
    private static T Expected<T>(object? value) where T : class =>
        value as T ?? throw new ApplicationFailureException(
            $"This step sends with {typeof(T).Name}, and was handed {value?.GetType().Name ?? "nothing"}.", nonRetryable: true);

    private string Link(string path) =>
        mail.PortalUrl.Length > 0
            ? $"{mail.PortalUrl.TrimEnd('/')}{path}"
            : throw new ApplicationFailureException(
                "Notifications:PortalUrl is not set, so the message would lead nowhere.", nonRetryable: true);

    private Task SendAsync(string to, string subject, MimeEntity body) =>
        mail.SendAsync(to, subject, body, ActivityExecutionContext.Current.CancellationToken);
}
