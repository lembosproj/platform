using DispatchR;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Webhooks;

/// <remarks>
/// Most changes to a webhook return the webhook, read again. Adding one and rotating its key return the key, the only
/// time it is shown.
/// </remarks>
[MutationType]
public static partial class WebhookMutations
{
    [Operation<AddGroupWebhookCommand>]
    public static async Task<WebhookSigningKeyModel> AddGroupWebhookAsync(
        AddGroupWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<AddGroupWebhookCommand, WebhookSigningKeyModel>(input, cancellationToken);

    [Operation<UpdateGroupWebhookCommand>]
    public static async Task<WebhookModel?> UpdateGroupWebhookAsync(
        UpdateGroupWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateGroupWebhookCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PauseGroupWebhookCommand>]
    public static async Task<WebhookModel?> PauseGroupWebhookAsync(
        PauseGroupWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PauseGroupWebhookCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ResumeGroupWebhookCommand>]
    public static async Task<WebhookModel?> ResumeGroupWebhookAsync(
        ResumeGroupWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ResumeGroupWebhookCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RotateWebhookSigningKeyCommand>]
    public static async Task<WebhookSigningKeyModel> RotateWebhookSigningKeyAsync(
        RotateWebhookSigningKeyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RotateWebhookSigningKeyCommand, WebhookSigningKeyModel>(input, cancellationToken);

    [Operation<RemoveGroupWebhookCommand>]
    public static async Task<Guid> RemoveGroupWebhookAsync(
        RemoveGroupWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RemoveGroupWebhookCommand, Guid>(input, cancellationToken);

    [Operation<SendWebhookTestEventCommand>]
    public static async Task<WebhookModel?> SendWebhookTestEventAsync(
        SendWebhookTestEventCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SendWebhookTestEventCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RedeliverWebhookDeliveryCommand>]
    public static async Task<Guid> RedeliverWebhookDeliveryAsync(
        RedeliverWebhookDeliveryCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RedeliverWebhookDeliveryCommand, Guid>(input, cancellationToken);

    // ── What the sender reports ──

    [Operation<RecordWebhookDeliveryCommand>]
    public static async Task<Guid> RecordWebhookDeliveryAsync(
        RecordWebhookDeliveryCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordWebhookDeliveryCommand, Guid>(input, cancellationToken);

    [Operation<ConnectWebhookCommand>]
    public static async Task<Guid> ConnectWebhookAsync(
        ConnectWebhookCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ConnectWebhookCommand, Guid>(input, cancellationToken);

    [Operation<RecordWebhookVerificationFailureCommand>]
    public static async Task<Guid> RecordWebhookVerificationFailureAsync(
        RecordWebhookVerificationFailureCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordWebhookVerificationFailureCommand, Guid>(input, cancellationToken);

    [Operation<PublishWebhookEventsCommand>]
    public static async Task<int> PublishWebhookEventsAsync(
        PublishWebhookEventsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<PublishWebhookEventsCommand, int>(input, cancellationToken);

    [Operation<RemoveWebhookDeliveriesPastRetentionCommand>]
    public static async Task<int> RemoveWebhookDeliveriesPastRetentionAsync(
        RemoveWebhookDeliveriesPastRetentionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RemoveWebhookDeliveriesPastRetentionCommand, int>(input, cancellationToken);

    private static async Task<WebhookModel?> Reread(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhookByIdQuery, WebhookModel?>(new GetWebhookByIdQuery(id), cancellationToken);
}
