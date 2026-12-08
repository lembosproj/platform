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
    [PortalOnly]
    [Operation<MarkNotificationsReadCommand>]
    public static Task<UnreadCountPayload> MarkNotificationsReadAsync(
        MarkNotificationsReadCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<MarkNotificationsReadCommand, int>(input, cancellationToken);
            return await UnreadAsync(mediator, cancellationToken);
        }, UnreadCountPayload.Of, UnreadCountPayload.Refused);

    [PortalOnly]
    [Operation<MarkNotificationUnreadCommand>]
    public static Task<UnreadCountPayload> MarkNotificationUnreadAsync(
        MarkNotificationUnreadCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<MarkNotificationUnreadCommand, Guid>(input, cancellationToken);
            return await UnreadAsync(mediator, cancellationToken);
        }, UnreadCountPayload.Of, UnreadCountPayload.Refused);

    [PortalOnly]
    [Operation<MarkAllNotificationsReadCommand>]
    public static Task<UnreadCountPayload> MarkAllNotificationsReadAsync(IMediator mediator, HostErrorMappings host, CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<MarkAllNotificationsReadCommand, int>(new MarkAllNotificationsReadCommand(), cancellationToken);
            return await UnreadAsync(mediator, cancellationToken);
        }, UnreadCountPayload.Of, UnreadCountPayload.Refused);

    // ── Where they go ──
    //
    // Each answers with the caller's settings read again: the Settings tab shows the whole of them, and one change can
    // move a destination between pending and connected.

    [Operation<SetMyNotificationTopicsCommand>]
    public static Task<NotificationSettingsPayload> SetMyNotificationTopicsAsync(
        SetMyNotificationTopicsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetMyNotificationTopicsCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<SetMyNotificationAddressCommand>]
    public static Task<NotificationSettingsPayload> SetMyNotificationAddressAsync(
        SetMyNotificationAddressCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetMyNotificationAddressCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<ConnectMyNotificationChannelCommand>]
    public static Task<NotificationSettingsPayload> ConnectMyNotificationChannelAsync(
        ConnectMyNotificationChannelCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ConnectMyNotificationChannelCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<RequestMyNotificationCodeCommand>]
    public static Task<NotificationSettingsPayload> RequestMyNotificationCodeAsync(
        RequestMyNotificationCodeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RequestMyNotificationCodeCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<RemoveMyNotificationChannelCommand>]
    public static Task<NotificationSettingsPayload> RemoveMyNotificationChannelAsync(
        RemoveMyNotificationChannelCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveMyNotificationChannelCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<AddGroupNotificationDestinationCommand>]
    public static Task<NotificationSettingsPayload> AddGroupNotificationDestinationAsync(
        AddGroupNotificationDestinationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<UpdateGroupNotificationDestinationCommand>]
    public static Task<NotificationSettingsPayload> UpdateGroupNotificationDestinationAsync(
        UpdateGroupNotificationDestinationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<RemoveGroupNotificationDestinationCommand>]
    public static Task<NotificationSettingsPayload> RemoveGroupNotificationDestinationAsync(
        RemoveGroupNotificationDestinationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveGroupNotificationDestinationCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<RequestNotificationDestinationCodeCommand>]
    public static Task<NotificationSettingsPayload> RequestNotificationDestinationCodeAsync(
        RequestNotificationDestinationCodeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RequestNotificationDestinationCodeCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    [Operation<ConnectNotificationDestinationCommand>]
    public static Task<NotificationSettingsPayload> ConnectNotificationDestinationAsync(
        ConnectNotificationDestinationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ConnectNotificationDestinationCommand, Guid>(input, cancellationToken);
            return await SettingsAsync(mediator, cancellationToken);
        }, NotificationSettingsPayload.Of, NotificationSettingsPayload.Refused);

    // ── What the sender reports ──

    [Operation<RecordNotificationDeliveryCommand>]
    public static Task<IdPayload> RecordNotificationDeliveryAsync(
        RecordNotificationDeliveryCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordNotificationDeliveryCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<IssueNotificationDestinationCodeCommand>]
    public static Task<NotificationDestinationCodePayload> IssueNotificationDestinationCodeAsync(
        IssueNotificationDestinationCodeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueNotificationDestinationCodeCommand, NotificationDestinationCodeModel?>(input, cancellationToken),
            NotificationDestinationCodePayload.Of,
            NotificationDestinationCodePayload.Refused);

    [Operation<RecordNotificationDestinationCodePostCommand>]
    public static Task<IdPayload> RecordNotificationDestinationCodePostAsync(
        RecordNotificationDestinationCodePostCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordNotificationDestinationCodePostCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    private static async Task<NotificationSettingsModel> SettingsAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetMyNotificationSettingsQuery, NotificationSettingsModel>(
            new GetMyNotificationSettingsQuery(), cancellationToken);

    private static async Task<int> UnreadAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUnreadNotificationCountQuery, int>(new GetUnreadNotificationCountQuery(), cancellationToken);
}

public sealed record NotificationSettingsPayload(NotificationSettingsModel? NotificationSettings, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static NotificationSettingsPayload Of(NotificationSettingsModel notificationSettings) => new(notificationSettings, []);

    internal static NotificationSettingsPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record NotificationDestinationCodePayload(NotificationDestinationCodeModel? NotificationDestinationCode, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static NotificationDestinationCodePayload Of(NotificationDestinationCodeModel? notificationDestinationCode) => new(notificationDestinationCode, []);

    internal static NotificationDestinationCodePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

/// <summary>The caller's unread notifications after a change to what they have read, or why it was refused.</summary>
public sealed record UnreadCountPayload(int? Unread, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static UnreadCountPayload Of(int unread) => new(unread, []);

    internal static UnreadCountPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
