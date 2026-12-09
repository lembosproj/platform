using DispatchR;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Webhooks;

/// <remarks>
/// Most changes to a webhook answer with the webhook, read again, in their payload. Adding one and rotating its key
/// answer with the key, the only time it is shown.
/// </remarks>
[MutationType]
public static partial class WebhookMutations
{
    [Operation<AddGroupWebhookCommand>]
    public static Task<WebhookSigningKeyPayload> AddGroupWebhookAsync(
        AddGroupWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<AddGroupWebhookCommand, WebhookSigningKeyModel>(input, cancellationToken),
            WebhookSigningKeyPayload.Of,
            WebhookSigningKeyPayload.Refused);

    [Operation<UpdateGroupWebhookCommand>]
    public static Task<WebhookPayload> UpdateGroupWebhookAsync(
        UpdateGroupWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateGroupWebhookCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, WebhookPayload.Of, WebhookPayload.Refused);

    [Operation<SuspendGroupWebhookCommand>]
    public static Task<WebhookPayload> SuspendGroupWebhookAsync(
        SuspendGroupWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SuspendGroupWebhookCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, WebhookPayload.Of, WebhookPayload.Refused);

    [Operation<ResumeGroupWebhookCommand>]
    public static Task<WebhookPayload> ResumeGroupWebhookAsync(
        ResumeGroupWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ResumeGroupWebhookCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, WebhookPayload.Of, WebhookPayload.Refused);

    [Operation<RotateWebhookSigningKeyCommand>]
    public static Task<WebhookSigningKeyPayload> RotateWebhookSigningKeyAsync(
        RotateWebhookSigningKeyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RotateWebhookSigningKeyCommand, WebhookSigningKeyModel>(input, cancellationToken),
            WebhookSigningKeyPayload.Of,
            WebhookSigningKeyPayload.Refused);

    [Operation<RemoveGroupWebhookCommand>]
    public static Task<IdPayload> RemoveGroupWebhookAsync(
        RemoveGroupWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RemoveGroupWebhookCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<SendWebhookTestEventCommand>]
    public static Task<WebhookPayload> SendWebhookTestEventAsync(
        SendWebhookTestEventCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SendWebhookTestEventCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, WebhookPayload.Of, WebhookPayload.Refused);

    [Operation<RedeliverWebhookDeliveryCommand>]
    public static Task<IdPayload> RedeliverWebhookDeliveryAsync(
        RedeliverWebhookDeliveryCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RedeliverWebhookDeliveryCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    // ── What the sender reports ──

    [Operation<RecordWebhookDeliveryCommand>]
    public static Task<IdPayload> RecordWebhookDeliveryAsync(
        RecordWebhookDeliveryCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordWebhookDeliveryCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<ConnectWebhookCommand>]
    public static Task<IdPayload> ConnectWebhookAsync(
        ConnectWebhookCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ConnectWebhookCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordWebhookVerificationFailureCommand>]
    public static Task<IdPayload> RecordWebhookVerificationFailureAsync(
        RecordWebhookVerificationFailureCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordWebhookVerificationFailureCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<PublishWebhookEventsCommand>]
    public static Task<CountPayload> PublishWebhookEventsAsync(
        PublishWebhookEventsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<PublishWebhookEventsCommand, int>(input, cancellationToken),
            CountPayload.Of,
            CountPayload.Refused);

    [Operation<RemoveWebhookDeliveriesPastRetentionCommand>]
    public static Task<CountPayload> RemoveWebhookDeliveriesPastRetentionAsync(
        RemoveWebhookDeliveriesPastRetentionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RemoveWebhookDeliveriesPastRetentionCommand, int>(input, cancellationToken),
            CountPayload.Of,
            CountPayload.Refused);

    private static async Task<WebhookModel?> Reread(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhookByIdQuery, WebhookModel?>(new GetWebhookByIdQuery(id), cancellationToken);
}

public sealed record WebhookSigningKeyPayload(WebhookSigningKeyModel? WebhookSigningKey, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static WebhookSigningKeyPayload Of(WebhookSigningKeyModel webhookSigningKey) => new(webhookSigningKey, []);

    internal static WebhookSigningKeyPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record WebhookPayload(WebhookModel? Webhook, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static WebhookPayload Of(WebhookModel? webhook) => new(webhook, []);

    internal static WebhookPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
