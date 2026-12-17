using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Components;

/// <remarks>Every mutation's payload holds the component, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ComponentMutations
{
    [Operation<CreateComponentCommand>]
    public static Task<ComponentPayload> CreateComponentAsync(
        CreateComponentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateComponentCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<RenameComponentCommand>]
    public static Task<ComponentPayload> RenameComponentAsync(
        RenameComponentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameComponentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateComponentMetadataCommand>]
    public static Task<ComponentPayload> UpdateComponentMetadataAsync(
        UpdateComponentMetadataCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateComponentMetadataCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<ChangeComponentOwnerCommand>]
    public static Task<ComponentPayload> ChangeComponentOwnerAsync(
        ChangeComponentOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeComponentOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<ChangeComponentBlueprintCommand>]
    public static Task<ComponentPayload> ChangeComponentBlueprintAsync(
        ChangeComponentBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeComponentBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<ChangeComponentLifecycleCommand>]
    public static Task<ComponentPayload> ChangeComponentLifecycleAsync(
        ChangeComponentLifecycleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeComponentLifecycleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<ChangeComponentSoftwareSystemCommand>]
    public static Task<ComponentPayload> ChangeComponentSoftwareSystemAsync(
        ChangeComponentSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeComponentSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    /// <summary>Moves the component under another parent, or detaches it when null.</summary>
    [Operation<ChangeComponentParentCommand>]
    public static Task<ComponentPayload> ChangeComponentParentAsync(
        ChangeComponentParentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeComponentParentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<SetComponentDependenciesCommand>]
    public static Task<ComponentPayload> SetComponentDependenciesAsync(
        SetComponentDependenciesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetComponentDependenciesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    /// <summary>Takes the component out of service without deleting it.</summary>
    [Operation<ArchiveComponentCommand>]
    public static Task<ComponentPayload> ArchiveComponentAsync(
        ArchiveComponentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveComponentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    [Operation<RestoreComponentCommand>]
    public static Task<ComponentPayload> RestoreComponentAsync(
        RestoreComponentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreComponentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    /// <summary>
    /// Sets where the component's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetComponentDocumentationSourceCommand>]
    public static Task<ComponentPayload> SetComponentDocumentationSourceAsync(
        SetComponentDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetComponentDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    /// <summary>Reads the component's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshComponentDocumentationCommand>]
    public static Task<ComponentPayload> RefreshComponentDocumentationAsync(
        RefreshComponentDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshComponentDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ComponentPayload.Of, ComponentPayload.Refused);

    private static async Task<ComponentModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentByIdQuery, ComponentModel?>(
            new GetComponentByIdQuery(id), cancellationToken);
}

public sealed record ComponentPayload(ComponentModel? Component, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ComponentPayload Of(ComponentModel? component) => new(component, []);

    internal static ComponentPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
