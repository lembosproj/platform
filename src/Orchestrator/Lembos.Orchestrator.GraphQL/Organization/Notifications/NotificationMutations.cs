using DispatchR;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Notifications;

/// <remarks>
/// The mark-read mutations return the caller's unread count, read again after the change, because that is the number
/// the bell shows next.
/// </remarks>
[MutationType]
public static partial class NotificationMutations
{
    [Operation<MarkNotificationsReadCommand>]
    public static async Task<int> MarkNotificationsReadAsync(
        MarkNotificationsReadCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<MarkNotificationsReadCommand, int>(input, cancellationToken);
        return await UnreadAsync(mediator, cancellationToken);
    }

    [Operation<MarkNotificationUnreadCommand>]
    public static async Task<int> MarkNotificationUnreadAsync(
        MarkNotificationUnreadCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<MarkNotificationUnreadCommand, Guid>(input, cancellationToken);
        return await UnreadAsync(mediator, cancellationToken);
    }

    [Operation<MarkAllNotificationsReadCommand>]
    public static async Task<int> MarkAllNotificationsReadAsync(IMediator mediator, CancellationToken cancellationToken)
    {
        await mediator.SendAsync<MarkAllNotificationsReadCommand, int>(new MarkAllNotificationsReadCommand(), cancellationToken);
        return await UnreadAsync(mediator, cancellationToken);
    }

    [Operation<DeliverNotificationsCommand>]
    public static async Task<int> DeliverNotificationsAsync(
        DeliverNotificationsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<DeliverNotificationsCommand, int>(input, cancellationToken);

    // ── Where they go ──
    //
    // Each answers with the caller's settings read again: the Settings tab shows the whole of them, and one change can
    // move a destination between pending and connected.

    [Operation<SetMyNotificationTopicsCommand>]
    public static async Task<NotificationSettingsModel> SetMyNotificationTopicsAsync(
        SetMyNotificationTopicsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetMyNotificationTopicsCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<SetMyNotificationAddressCommand>]
    public static async Task<NotificationSettingsModel> SetMyNotificationAddressAsync(
        SetMyNotificationAddressCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetMyNotificationAddressCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<ConnectMyNotificationChannelCommand>]
    public static async Task<NotificationSettingsModel> ConnectMyNotificationChannelAsync(
        ConnectMyNotificationChannelCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ConnectMyNotificationChannelCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<RequestMyNotificationCodeCommand>]
    public static async Task<NotificationSettingsModel> RequestMyNotificationCodeAsync(
        RequestMyNotificationCodeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RequestMyNotificationCodeCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<RemoveMyNotificationChannelCommand>]
    public static async Task<NotificationSettingsModel> RemoveMyNotificationChannelAsync(
        RemoveMyNotificationChannelCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveMyNotificationChannelCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<AddGroupNotificationDestinationCommand>]
    public static async Task<NotificationSettingsModel> AddGroupNotificationDestinationAsync(
        AddGroupNotificationDestinationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<UpdateGroupNotificationDestinationCommand>]
    public static async Task<NotificationSettingsModel> UpdateGroupNotificationDestinationAsync(
        UpdateGroupNotificationDestinationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<RemoveGroupNotificationDestinationCommand>]
    public static async Task<NotificationSettingsModel> RemoveGroupNotificationDestinationAsync(
        RemoveGroupNotificationDestinationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<RequestNotificationDestinationCodeCommand>]
    public static async Task<NotificationSettingsModel> RequestNotificationDestinationCodeAsync(
        RequestNotificationDestinationCodeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RequestNotificationDestinationCodeCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    [Operation<ConnectNotificationDestinationCommand>]
    public static async Task<NotificationSettingsModel> ConnectNotificationDestinationAsync(
        ConnectNotificationDestinationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ConnectNotificationDestinationCommand, Guid>(input, cancellationToken);
        return await SettingsAsync(mediator, cancellationToken);
    }

    // ── What the sender reports ──

    [Operation<RecordNotificationDeliveryCommand>]
    public static async Task<Guid> RecordNotificationDeliveryAsync(
        RecordNotificationDeliveryCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordNotificationDeliveryCommand, Guid>(input, cancellationToken);

    [Operation<IssueNotificationDestinationCodeCommand>]
    public static async Task<NotificationDestinationCodeModel?> IssueNotificationDestinationCodeAsync(
        IssueNotificationDestinationCodeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueNotificationDestinationCodeCommand, NotificationDestinationCodeModel?>(input, cancellationToken);

    [Operation<RecordNotificationDestinationCodePostCommand>]
    public static async Task<Guid> RecordNotificationDestinationCodePostAsync(
        RecordNotificationDestinationCodePostCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordNotificationDestinationCodePostCommand, Guid>(input, cancellationToken);

    private static async Task<NotificationSettingsModel> SettingsAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetMyNotificationSettingsQuery, NotificationSettingsModel>(
            new GetMyNotificationSettingsQuery(), cancellationToken);

    private static async Task<int> UnreadAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUnreadNotificationCountQuery, int>(new GetUnreadNotificationCountQuery(), cancellationToken);
}
