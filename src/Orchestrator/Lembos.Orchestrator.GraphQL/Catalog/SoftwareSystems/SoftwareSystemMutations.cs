using DispatchR;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

/// <remarks>Every mutation returns the system, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class SoftwareSystemMutations
{
    [Operation<CreateSoftwareSystemCommand>]
    public static async Task<SoftwareSystemModel?> CreateSoftwareSystemAsync(
        CreateSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameSoftwareSystemCommand>]
    public static async Task<SoftwareSystemModel?> RenameSoftwareSystemAsync(
        RenameSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateSoftwareSystemMetadataCommand>]
    public static async Task<SoftwareSystemModel?> UpdateSoftwareSystemMetadataAsync(
        UpdateSoftwareSystemMetadataCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateSoftwareSystemMetadataCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeSoftwareSystemOwnerCommand>]
    public static async Task<SoftwareSystemModel?> ChangeSoftwareSystemOwnerAsync(
        ChangeSoftwareSystemOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeSoftwareSystemOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Files the system under a business domain, or detaches it when null.</summary>
    [Operation<ChangeSoftwareSystemBusinessDomainCommand>]
    public static async Task<SoftwareSystemModel?> ChangeSoftwareSystemBusinessDomainAsync(
        ChangeSoftwareSystemBusinessDomainCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeSoftwareSystemBusinessDomainCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the system out of service without deleting it.</summary>
    [Operation<ArchiveSoftwareSystemCommand>]
    public static async Task<SoftwareSystemModel?> ArchiveSoftwareSystemAsync(
        ArchiveSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreSoftwareSystemCommand>]
    public static async Task<SoftwareSystemModel?> RestoreSoftwareSystemAsync(
        RestoreSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<SoftwareSystemModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByIdQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByIdQuery(id), cancellationToken);
}
