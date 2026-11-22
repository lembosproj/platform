using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Components;

/// <remarks>Every mutation returns the component, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ComponentMutations
{
    [Operation<CreateComponentCommand>]
    public static async Task<ComponentModel?> CreateComponentAsync(
        CreateComponentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateComponentCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameComponentCommand>]
    public static async Task<ComponentModel?> RenameComponentAsync(
        RenameComponentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameComponentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateComponentMetadataCommand>]
    public static async Task<ComponentModel?> UpdateComponentMetadataAsync(
        UpdateComponentMetadataCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateComponentMetadataCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeComponentOwnerCommand>]
    public static async Task<ComponentModel?> ChangeComponentOwnerAsync(
        ChangeComponentOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeComponentOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeComponentBlueprintCommand>]
    public static async Task<ComponentModel?> ChangeComponentBlueprintAsync(
        ChangeComponentBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeComponentBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeComponentLifecycleCommand>]
    public static async Task<ComponentModel?> ChangeComponentLifecycleAsync(
        ChangeComponentLifecycleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeComponentLifecycleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeComponentSoftwareSystemCommand>]
    public static async Task<ComponentModel?> ChangeComponentSoftwareSystemAsync(
        ChangeComponentSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeComponentSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Moves the component under another parent, or detaches it when null.</summary>
    [Operation<ChangeComponentParentCommand>]
    public static async Task<ComponentModel?> ChangeComponentParentAsync(
        ChangeComponentParentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeComponentParentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceComponentDependenciesCommand>]
    public static async Task<ComponentModel?> ReplaceComponentDependenciesAsync(
        ReplaceComponentDependenciesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceComponentDependenciesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the component out of service without deleting it.</summary>
    [Operation<ArchiveComponentCommand>]
    public static async Task<ComponentModel?> ArchiveComponentAsync(
        ArchiveComponentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveComponentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreComponentCommand>]
    public static async Task<ComponentModel?> RestoreComponentAsync(
        RestoreComponentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreComponentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<ComponentModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentByIdQuery, ComponentModel?>(
            new GetComponentByIdQuery(id), cancellationToken);
}
