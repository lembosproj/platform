using DispatchR;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

/// <remarks>Every mutation's payload holds the business domain, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class BusinessDomainMutations
{
    [Operation<CreateBusinessDomainCommand>]
    public static Task<BusinessDomainPayload> CreateBusinessDomainAsync(
        CreateBusinessDomainCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateBusinessDomainCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    [Operation<RenameBusinessDomainCommand>]
    public static Task<BusinessDomainPayload> RenameBusinessDomainAsync(
        RenameBusinessDomainCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameBusinessDomainCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateBusinessDomainMetadataCommand>]
    public static Task<BusinessDomainPayload> UpdateBusinessDomainMetadataAsync(
        UpdateBusinessDomainMetadataCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateBusinessDomainMetadataCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    [Operation<ChangeBusinessDomainOwnerCommand>]
    public static Task<BusinessDomainPayload> ChangeBusinessDomainOwnerAsync(
        ChangeBusinessDomainOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeBusinessDomainOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>Changes the domain's type — a business area or a capability.</summary>
    [Operation<ChangeBusinessDomainTypeCommand>]
    public static Task<BusinessDomainPayload> ChangeBusinessDomainTypeAsync(
        ChangeBusinessDomainTypeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeBusinessDomainTypeCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>Moves the domain under another parent, or detaches it when null.</summary>
    [Operation<ChangeBusinessDomainParentCommand>]
    public static Task<BusinessDomainPayload> ChangeBusinessDomainParentAsync(
        ChangeBusinessDomainParentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeBusinessDomainParentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>Takes the domain out of service without deleting it.</summary>
    [Operation<ArchiveBusinessDomainCommand>]
    public static Task<BusinessDomainPayload> ArchiveBusinessDomainAsync(
        ArchiveBusinessDomainCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveBusinessDomainCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    [Operation<RestoreBusinessDomainCommand>]
    public static Task<BusinessDomainPayload> RestoreBusinessDomainAsync(
        RestoreBusinessDomainCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreBusinessDomainCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>
    /// Sets where the business domain's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetBusinessDomainDocumentationSourceCommand>]
    public static Task<BusinessDomainPayload> SetBusinessDomainDocumentationSourceAsync(
        SetBusinessDomainDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBusinessDomainDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    /// <summary>Reads the business domain's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshBusinessDomainDocumentationCommand>]
    public static Task<BusinessDomainPayload> RefreshBusinessDomainDocumentationAsync(
        RefreshBusinessDomainDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshBusinessDomainDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BusinessDomainPayload.Of, BusinessDomainPayload.Refused);

    private static async Task<BusinessDomainModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
            new GetBusinessDomainByIdQuery(id), cancellationToken);
}

public sealed record BusinessDomainPayload(BusinessDomainModel? BusinessDomain, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static BusinessDomainPayload Of(BusinessDomainModel? businessDomain) => new(businessDomain, []);

    internal static BusinessDomainPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
