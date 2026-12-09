using DispatchR;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

/// <remarks>
/// Every mutation's payload holds the spec, re-read by the input's id (see ADR009). The drafting commands return the
/// new child's id, so re-reading that would return null.
/// </remarks>
[MutationType]
public static partial class InstanceSpecMutations
{
    [Operation<CreateInstanceSpecCommand>]
    public static Task<InstanceSpecPayload> CreateInstanceSpecAsync(
        CreateInstanceSpecCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateInstanceSpecCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    [Operation<ChangeInstanceSpecOwnerCommand>]
    public static Task<InstanceSpecPayload> ChangeInstanceSpecOwnerAsync(
        ChangeInstanceSpecOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeInstanceSpecOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>
    /// Stops the subject's releases at the stops that the scope covers: every stop, or only those into the named
    /// environments and stages. They stay stopped until they are resumed. A deployment already going finishes.
    /// </summary>
    [Operation<SuspendInstanceSpecReleasesCommand>]
    public static Task<InstanceSpecPayload> SuspendInstanceSpecReleasesAsync(
        SuspendInstanceSpecReleasesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SuspendInstanceSpecReleasesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Lets the subject's releases continue, each from where it stopped.</summary>
    [Operation<ResumeInstanceSpecReleasesCommand>]
    public static Task<InstanceSpecPayload> ResumeInstanceSpecReleasesAsync(
        ResumeInstanceSpecReleasesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ResumeInstanceSpecReleasesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>
    /// Starts a version as a draft written against a blueprint version, empty or copied from another version. Each
    /// section is then saved on its own. Nothing is checked against the blueprint until the draft is published.
    /// </summary>
    [Operation<StartInstanceSpecDraftCommand>]
    public static Task<InstanceSpecPayload> StartInstanceSpecDraftAsync(
        StartInstanceSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<StartInstanceSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>
    /// Sets the blueprint version a draft is written against, and the chart it pins. The draft's values are kept.
    /// </summary>
    [Operation<SetInstanceSpecDraftBlueprintCommand>]
    public static Task<InstanceSpecPayload> SetInstanceSpecDraftBlueprintAsync(
        SetInstanceSpecDraftBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetInstanceSpecDraftBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Sets where a draft runs, and the path a release walks through it.</summary>
    [Operation<SetInstanceSpecDraftDeliveryCommand>]
    public static Task<InstanceSpecPayload> SetInstanceSpecDraftDeliveryAsync(
        SetInstanceSpecDraftDeliveryCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetInstanceSpecDraftDeliveryCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Sets a draft's values, and what each environment it is placed in supplies instead.</summary>
    [Operation<SetInstanceSpecDraftInputsCommand>]
    public static Task<InstanceSpecPayload> SetInstanceSpecDraftInputsAsync(
        SetInstanceSpecDraftInputsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetInstanceSpecDraftInputsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Sets what may be done to a resource's realisation once nothing asks for it.</summary>
    [Operation<SetInstanceSpecDraftRetentionCommand>]
    public static Task<InstanceSpecPayload> SetInstanceSpecDraftRetentionAsync(
        SetInstanceSpecDraftRetentionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetInstanceSpecDraftRetentionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    [Operation<SetInstanceSpecDraftNotesCommand>]
    public static Task<InstanceSpecPayload> SetInstanceSpecDraftNotesAsync(
        SetInstanceSpecDraftNotesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetInstanceSpecDraftNotesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Corrects a draft's tag. A published tag never changes.</summary>
    [Operation<RenameInstanceSpecDraftCommand>]
    public static Task<InstanceSpecPayload> RenameInstanceSpecDraftAsync(
        RenameInstanceSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameInstanceSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its owner whatever the version's status, so a withdrawn
    /// draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardInstanceSpecDraftCommand>]
    public static Task<InstanceSpecPayload> DiscardInstanceSpecDraftAsync(
        DiscardInstanceSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DiscardInstanceSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Adds a version and publishes it in one step.</summary>
    [Operation<PublishInstanceSpecVersionCommand>]
    public static Task<InstanceSpecPayload> PublishInstanceSpecVersionAsync(
        PublishInstanceSpecVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishInstanceSpecVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    [Operation<PublishInstanceSpecDraftCommand>]
    public static Task<InstanceSpecPayload> PublishInstanceSpecDraftAsync(
        PublishInstanceSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishInstanceSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecateInstanceSpecVersionCommand>]
    public static Task<InstanceSpecPayload> DeprecateInstanceSpecVersionAsync(
        DeprecateInstanceSpecVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DeprecateInstanceSpecVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);

    /// <summary>Takes a version out of service. Nothing may resolve from it.</summary>
    [Operation<WithdrawInstanceSpecVersionCommand>]
    public static Task<InstanceSpecPayload> WithdrawInstanceSpecVersionAsync(
        WithdrawInstanceSpecVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<WithdrawInstanceSpecVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, InstanceSpecPayload.Of, InstanceSpecPayload.Refused);
    private static async Task<InstanceSpecModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecByIdQuery, InstanceSpecModel?>(new GetInstanceSpecByIdQuery(id), cancellationToken);
}

public sealed record InstanceSpecPayload(InstanceSpecModel? InstanceSpec, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static InstanceSpecPayload Of(InstanceSpecModel? instanceSpec) => new(instanceSpec, []);

    internal static InstanceSpecPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
