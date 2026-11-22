using DispatchR;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

/// <remarks>
/// Every mutation returns the spec, re-read by the input's id (see ADR009). The drafting commands return the new
/// child's id, so re-reading that would return null.
/// </remarks>
[MutationType]
public static partial class InstanceSpecMutations
{
    [Operation<CreateInstanceSpecCommand>]
    public static async Task<InstanceSpecModel?> CreateInstanceSpecAsync(
        CreateInstanceSpecCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateInstanceSpecCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<ChangeInstanceSpecOwnerCommand>]
    public static async Task<InstanceSpecModel?> ChangeInstanceSpecOwnerAsync(
        ChangeInstanceSpecOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeInstanceSpecOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Stops the subject's releases at the stops that the scope covers: every stop, or only those into the named
    /// environments and stages. They stay stopped until they are resumed. A deployment already going finishes.
    /// </summary>
    [Operation<SuspendReleasesCommand>]
    public static async Task<InstanceSpecModel?> SuspendReleasesAsync(
        SuspendReleasesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SuspendReleasesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Lets the subject's releases continue, each from where it stopped.</summary>
    [Operation<ResumeReleasesCommand>]
    public static async Task<InstanceSpecModel?> ResumeReleasesAsync(
        ResumeReleasesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ResumeReleasesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Starts a version as a draft written against a blueprint version, empty or copied from another version. Each
    /// section is then saved on its own. Nothing is checked against the blueprint until the draft is published.
    /// </summary>
    [Operation<StartInstanceSpecDraftCommand>]
    public static async Task<InstanceSpecModel?> StartInstanceSpecDraftAsync(
        StartInstanceSpecDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<StartInstanceSpecDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Sets the blueprint version a draft is written against, and the chart it pins. The draft's values are kept.
    /// </summary>
    [Operation<SetInstanceSpecDraftBlueprintCommand>]
    public static async Task<InstanceSpecModel?> SetInstanceSpecDraftBlueprintAsync(
        SetInstanceSpecDraftBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetInstanceSpecDraftBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets where a draft runs, and the path a release walks through it.</summary>
    [Operation<SetInstanceSpecDraftDeliveryCommand>]
    public static async Task<InstanceSpecModel?> SetInstanceSpecDraftDeliveryAsync(
        SetInstanceSpecDraftDeliveryCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetInstanceSpecDraftDeliveryCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets a draft's values, and what each environment it is placed in supplies instead.</summary>
    [Operation<SetInstanceSpecDraftInputsCommand>]
    public static async Task<InstanceSpecModel?> SetInstanceSpecDraftInputsAsync(
        SetInstanceSpecDraftInputsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetInstanceSpecDraftInputsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets what may be done to a resource's realisation once nothing asks for it.</summary>
    [Operation<SetInstanceSpecDraftRetentionCommand>]
    public static async Task<InstanceSpecModel?> SetInstanceSpecDraftRetentionAsync(
        SetInstanceSpecDraftRetentionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetInstanceSpecDraftRetentionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetInstanceSpecDraftNotesCommand>]
    public static async Task<InstanceSpecModel?> SetInstanceSpecDraftNotesAsync(
        SetInstanceSpecDraftNotesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetInstanceSpecDraftNotesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Corrects a draft's tag. A published tag never changes.</summary>
    [Operation<RenameInstanceSpecDraftCommand>]
    public static async Task<InstanceSpecModel?> RenameInstanceSpecDraftAsync(
        RenameInstanceSpecDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameInstanceSpecDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its owner whatever the version's status, so a withdrawn
    /// draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardInstanceSpecDraftVersionCommand>]
    public static async Task<InstanceSpecModel?> DiscardInstanceSpecDraftVersionAsync(
        DiscardInstanceSpecDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DiscardInstanceSpecDraftVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Adds a version and publishes it in one step.</summary>
    [Operation<PublishInstanceSpecVersionCommand>]
    public static async Task<InstanceSpecModel?> PublishInstanceSpecVersionAsync(
        PublishInstanceSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishInstanceSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PublishExistingInstanceSpecVersionCommand>]
    public static async Task<InstanceSpecModel?> PublishExistingInstanceSpecVersionAsync(
        PublishExistingInstanceSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishExistingInstanceSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecateInstanceSpecVersionCommand>]
    public static async Task<InstanceSpecModel?> DeprecateInstanceSpecVersionAsync(
        DeprecateInstanceSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DeprecateInstanceSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes a version out of service. Nothing may resolve from it.</summary>
    [Operation<WithdrawInstanceSpecVersionCommand>]
    public static async Task<InstanceSpecModel?> WithdrawInstanceSpecVersionAsync(
        WithdrawInstanceSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<WithdrawInstanceSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<InstanceSpecModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecByIdQuery, InstanceSpecModel?>(new GetInstanceSpecByIdQuery(id), cancellationToken);
}
