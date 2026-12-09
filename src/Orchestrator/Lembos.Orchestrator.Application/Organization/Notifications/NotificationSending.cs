using System.Security.Cryptography;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

// ── What the Worker sends (ADR019) ──

/// <summary>One notification owed to one destination, ready to send.</summary>
/// <param name="To">
/// Where it goes. The address also says the channel. It is the recipient's account email as it is now, a group's email
/// address, a Slack member or channel, a person in Teams or a Teams channel.
/// </param>
/// <param name="LinkPath">The Portal path it leads to. The sender puts the Portal's origin in front of it.</param>
/// <param name="Status">A <c>DeliveryStatus</c>: <c>Pending</c>, <c>Sent</c>, <c>Failed</c> or <c>Skipped</c>.</param>
/// <param name="SkipReason">
/// Why nothing is to be sent. It is decided when the delivery is read, and the reason is that the recipient's account
/// is no longer active. The sender records the delivery as skipped instead of sending it.
/// </param>
/// <param name="SentBecause">
/// Why it reaches this address: whose setting sent it there. The message ends with this reason.
/// </param>
/// <param name="Label">
/// Its topic in a word or two, as the message labels it, for example <c>Plan approval</c> or <c>Failed check</c>.
/// </param>
/// <param name="Severity">
/// <c>Warning</c> for what waits for a decision, and <c>Error</c> for what failed. So the message stands out in the
/// same way as the inbox's mark.
/// </param>
/// <param name="Settlement">
/// How its question was answered, once it was answered. A message sent after the answer shows it, and a message posted
/// before is edited to show it.
/// </param>
/// <param name="PostedIn">Where a channel that edits its messages posted it: Slack's conversation, or Teams'.</param>
/// <param name="PostedAs">That message's id there.</param>
/// <param name="SettlementSeverity">
/// How that answer went: <c>Success</c>, <c>Error</c> or <c>Normal</c>. The edited message is marked by how it ended,
/// not by its question.
/// </param>
public sealed record NotificationDeliveryModel(
    Guid Id,
    NotificationAddressModel To,
    string Topic,
    string Title,
    string Summary,
    string LinkPath,
    string Status,
    string? SkipReason,
    string SentBecause,
    string Label,
    string Severity,
    string? Settlement = null,
    string? PostedIn = null,
    string? PostedAs = null,
    string? SettlementSeverity = null);

public interface INotificationDeliveryReadStore
{
    Task<NotificationDeliveryModel?> GetAsync(Guid id, CancellationToken ct = default);
}

[RequiresPermission(InternalPermissionNames.Notifications.Send)]
public sealed record GetNotificationDeliveryQuery(Guid Id) : IQuery<GetNotificationDeliveryQuery, NotificationDeliveryModel?>;

internal sealed class GetNotificationDeliveryQueryHandler(INotificationDeliveryReadStore store)
    : IRequestHandler<GetNotificationDeliveryQuery, ValueTask<NotificationDeliveryModel?>>
{
    public async ValueTask<NotificationDeliveryModel?> Handle(GetNotificationDeliveryQuery request, CancellationToken cancellationToken) =>
        await store.GetAsync(request.Id, cancellationToken);
}

/// <summary>How sending a delivery went. Once it is sent or skipped, reporting again changes nothing.</summary>
/// <param name="Outcome">A <c>DeliveryStatus</c>: <c>Sent</c>, <c>Failed</c> or <c>Skipped</c>.</param>
/// <param name="Reason">Why it failed, or why it was skipped.</param>
/// <param name="PostedIn">
/// Where a channel that edits its messages posted it: Slack's conversation, or Teams'. An answer can then edit the
/// message.
/// </param>
/// <param name="PostedAs">That message's id there: Slack's timestamp, Teams' activity id.</param>
[RequiresPermission(InternalPermissionNames.Notifications.Send)]
public sealed record RecordNotificationDeliveryCommand(
    Guid Id,
    string Outcome,
    string? Reason = null,
    string? PostedIn = null,
    string? PostedAs = null) : ICommand<RecordNotificationDeliveryCommand>;

internal sealed class RecordNotificationDeliveryCommandHandler(INotificationDeliveryRepository repository, TimeProvider clock)
    : IRequestHandler<RecordNotificationDeliveryCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordNotificationDeliveryCommand request, CancellationToken cancellationToken)
    {
        var delivery = await repository.GetAsync(request.Id, cancellationToken)
                       ?? throw new NotFoundException("NotificationDelivery", request.Id);

        delivery.Record(
            RequestMapping.ToEnum<DeliveryStatus>(request.Outcome, "outcome"), request.Reason, clock.GetUtcNow(),
            request.PostedIn, request.PostedAs);
        return delivery.Id;
    }
}

/// <summary>A code to send to a destination waiting to be connected, and where to send it.</summary>
/// <param name="To">
/// Where to send it. It is never an account's email, because that destination is connected at once.
/// </param>
/// <param name="Code">The plain code, for this one message. The destination keeps only its hash.</param>
/// <param name="GroupName">
/// The group the address was added for, so the message says whose notifications it would get. Null for a person's own
/// address.
/// </param>
public sealed record NotificationDestinationCodeModel(
    Guid DestinationId,
    NotificationAddressModel To,
    string? GroupName,
    string Code);

/// <summary>
/// Issues the code that proves messages sent to a destination arrive, for the Worker to send there. It replaces any
/// earlier code.
/// </summary>
/// <remarks>
/// The code is issued when it is sent, not when the destination was added. So the plain code never stays in a trigger
/// row or in a workflow's history for longer than one activity. A retried send issues a new code.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Notifications.Send)]
public sealed record IssueNotificationDestinationCodeCommand(Guid Id)
    : ICommand<IssueNotificationDestinationCodeCommand, NotificationDestinationCodeModel?>;

internal sealed class IssueNotificationDestinationCodeCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    TimeProvider clock)
    : IRequestHandler<IssueNotificationDestinationCodeCommand, ValueTask<NotificationDestinationCodeModel?>>
{
    public async ValueTask<NotificationDestinationCodeModel?> Handle(
        IssueNotificationDestinationCodeCommand request,
        CancellationToken cancellationToken)
    {
        // Removed or connected meanwhile: nothing is owed, which the Worker reads as done.
        if (await repository.GetAsync(request.Id, cancellationToken) is not { IsConnected: false } destination)
            return null;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        destination.IssueCode(code, clock.GetUtcNow());

        var group = destination.OwnerType == DestinationOwner.Group
            ? (await groups.GetAsync(destination.OwnerId, cancellationToken))?.Name ?? "a group"
            : null;

        return new NotificationDestinationCodeModel(
            destination.Id, NotificationAddressMapping.ToModel(destination.Address, accountEmail: null), group, code);
    }
}

/// <summary>Where a destination's latest code was posted, so the post can say what happened to it.</summary>
/// <param name="PostedIn">Slack's conversation, or Teams'.</param>
/// <param name="PostedAs">The message's id there: Slack's timestamp, Teams' activity id.</param>
[RequiresPermission(InternalPermissionNames.Notifications.Send)]
public sealed record RecordNotificationDestinationCodePostCommand(Guid Id, string PostedIn, string PostedAs)
    : ICommand<RecordNotificationDestinationCodePostCommand>;

internal sealed class RecordNotificationDestinationCodePostCommandHandler(INotificationDestinationRepository repository)
    : IRequestHandler<RecordNotificationDestinationCodePostCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordNotificationDestinationCodePostCommand request, CancellationToken cancellationToken)
    {
        // Removed meanwhile: there is nothing left for the post to say, and the Worker reads that as done.
        if (await repository.GetAsync(request.Id, cancellationToken) is not { } destination)
            return request.Id;

        destination.RecordCodePost(request.PostedIn, request.PostedAs);
        return destination.Id;
    }
}
