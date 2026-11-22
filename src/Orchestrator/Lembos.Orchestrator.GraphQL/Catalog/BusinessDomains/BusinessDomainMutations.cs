using DispatchR;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

/// <remarks>Every mutation returns the business domain, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class BusinessDomainMutations
{
    [Operation<CreateBusinessDomainCommand>]
    public static async Task<BusinessDomainModel?> CreateBusinessDomainAsync(
        CreateBusinessDomainCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateBusinessDomainCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameBusinessDomainCommand>]
    public static async Task<BusinessDomainModel?> RenameBusinessDomainAsync(
        RenameBusinessDomainCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameBusinessDomainCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateBusinessDomainMetadataCommand>]
    public static async Task<BusinessDomainModel?> UpdateBusinessDomainMetadataAsync(
        UpdateBusinessDomainMetadataCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateBusinessDomainMetadataCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeBusinessDomainOwnerCommand>]
    public static async Task<BusinessDomainModel?> ChangeBusinessDomainOwnerAsync(
        ChangeBusinessDomainOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeBusinessDomainOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the domain's type — a business area or a capability.</summary>
    [Operation<ChangeBusinessDomainTypeCommand>]
    public static async Task<BusinessDomainModel?> ChangeBusinessDomainTypeAsync(
        ChangeBusinessDomainTypeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeBusinessDomainTypeCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Moves the domain under another parent, or detaches it when null.</summary>
    [Operation<ChangeBusinessDomainParentCommand>]
    public static async Task<BusinessDomainModel?> ChangeBusinessDomainParentAsync(
        ChangeBusinessDomainParentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeBusinessDomainParentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the domain out of service without deleting it.</summary>
    [Operation<ArchiveBusinessDomainCommand>]
    public static async Task<BusinessDomainModel?> ArchiveBusinessDomainAsync(
        ArchiveBusinessDomainCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveBusinessDomainCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreBusinessDomainCommand>]
    public static async Task<BusinessDomainModel?> RestoreBusinessDomainAsync(
        RestoreBusinessDomainCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreBusinessDomainCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<BusinessDomainModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
            new GetBusinessDomainByIdQuery(id), cancellationToken);
}
