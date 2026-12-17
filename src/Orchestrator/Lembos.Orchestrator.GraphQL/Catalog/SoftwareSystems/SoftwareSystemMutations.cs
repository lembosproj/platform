using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

/// <remarks>Every mutation's payload holds the system, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class SoftwareSystemMutations
{
    [Operation<CreateSoftwareSystemCommand>]
    public static Task<SoftwareSystemPayload> CreateSoftwareSystemAsync(
        CreateSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    [Operation<RenameSoftwareSystemCommand>]
    public static Task<SoftwareSystemPayload> RenameSoftwareSystemAsync(
        RenameSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateSoftwareSystemMetadataCommand>]
    public static Task<SoftwareSystemPayload> UpdateSoftwareSystemMetadataAsync(
        UpdateSoftwareSystemMetadataCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateSoftwareSystemMetadataCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    [Operation<ChangeSoftwareSystemOwnerCommand>]
    public static Task<SoftwareSystemPayload> ChangeSoftwareSystemOwnerAsync(
        ChangeSoftwareSystemOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeSoftwareSystemOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    /// <summary>Files the system under a business domain, or detaches it when null.</summary>
    [Operation<ChangeSoftwareSystemBusinessDomainCommand>]
    public static Task<SoftwareSystemPayload> ChangeSoftwareSystemBusinessDomainAsync(
        ChangeSoftwareSystemBusinessDomainCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeSoftwareSystemBusinessDomainCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    /// <summary>Takes the system out of service without deleting it.</summary>
    [Operation<ArchiveSoftwareSystemCommand>]
    public static Task<SoftwareSystemPayload> ArchiveSoftwareSystemAsync(
        ArchiveSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    [Operation<RestoreSoftwareSystemCommand>]
    public static Task<SoftwareSystemPayload> RestoreSoftwareSystemAsync(
        RestoreSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    /// <summary>
    /// Sets where the software system's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetSoftwareSystemDocumentationSourceCommand>]
    public static Task<SoftwareSystemPayload> SetSoftwareSystemDocumentationSourceAsync(
        SetSoftwareSystemDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetSoftwareSystemDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    /// <summary>Reads the software system's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshSoftwareSystemDocumentationCommand>]
    public static Task<SoftwareSystemPayload> RefreshSoftwareSystemDocumentationAsync(
        RefreshSoftwareSystemDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshSoftwareSystemDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SoftwareSystemPayload.Of, SoftwareSystemPayload.Refused);

    private static async Task<SoftwareSystemModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByIdQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByIdQuery(id), cancellationToken);
}

public sealed record SoftwareSystemPayload(SoftwareSystemModel? SoftwareSystem, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static SoftwareSystemPayload Of(SoftwareSystemModel? softwareSystem) => new(softwareSystem, []);

    internal static SoftwareSystemPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
