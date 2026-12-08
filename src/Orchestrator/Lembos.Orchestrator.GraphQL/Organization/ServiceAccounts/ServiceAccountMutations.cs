using DispatchR;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.ServiceAccounts;

[MutationType]
public static partial class ServiceAccountMutations
{
    // ── A team's machine ──

    /// <remarks>
    /// Returns the credential, not the account, because the private key exists only in this reply. The caller reads
    /// the account by id afterwards.
    /// </remarks>
    [Operation<CreateServiceAccountCommand>]
    public static Task<ServiceAccountCredentialPayload> CreateServiceAccountAsync(
        CreateServiceAccountCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<CreateServiceAccountCommand, ServiceAccountCredential>(input, cancellationToken),
            ServiceAccountCredentialPayload.Of,
            ServiceAccountCredentialPayload.Refused);

    [Operation<GenerateServiceAccountKeyCommand>]
    public static Task<ServiceAccountCredentialPayload> GenerateServiceAccountKeyAsync(
        GenerateServiceAccountKeyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<GenerateServiceAccountKeyCommand, ServiceAccountCredential>(input, cancellationToken),
            ServiceAccountCredentialPayload.Of,
            ServiceAccountCredentialPayload.Refused);

    [Operation<AddServiceAccountKeyCommand>]
    public static Task<ServiceAccountPayload> AddServiceAccountKeyAsync(
        AddServiceAccountKeyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddServiceAccountKeyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<RemoveServiceAccountKeyCommand>]
    public static Task<ServiceAccountPayload> RemoveServiceAccountKeyAsync(
        RemoveServiceAccountKeyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveServiceAccountKeyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    /// <summary>
    /// Returns the id alone, because the caller is the sync, which may not read the account.
    /// </summary>
    [Operation<ConfirmServiceAccountProvisionedCommand>]
    public static Task<IdPayload> ConfirmServiceAccountProvisionedAsync(
        ConfirmServiceAccountProvisionedCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ConfirmServiceAccountProvisionedCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<AssignServiceAccountRoleCommand>]
    public static Task<ServiceAccountPayload> AssignServiceAccountRoleAsync(
        AssignServiceAccountRoleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AssignServiceAccountRoleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<RemoveServiceAccountRoleCommand>]
    public static Task<ServiceAccountPayload> RemoveServiceAccountRoleAsync(
        RemoveServiceAccountRoleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveServiceAccountRoleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<ArchiveServiceAccountCommand>]
    public static Task<ServiceAccountPayload> ArchiveServiceAccountAsync(
        ArchiveServiceAccountCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveServiceAccountCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<RestoreServiceAccountCommand>]
    public static Task<ServiceAccountPayload> RestoreServiceAccountAsync(
        RestoreServiceAccountCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreServiceAccountCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    // ── Reach ──

    [Operation<GrantServiceAccountReachCommand>]
    public static Task<ServiceAccountPayload> GrantServiceAccountReachAsync(
        GrantServiceAccountReachCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<GrantServiceAccountReachCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<RevokeServiceAccountReachCommand>]
    public static Task<ServiceAccountPayload> RevokeServiceAccountReachAsync(
        RevokeServiceAccountReachCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RevokeServiceAccountReachCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<GrantServiceAccountOrganizationReachCommand>]
    public static Task<ServiceAccountPayload> GrantServiceAccountOrganizationReachAsync(
        GrantServiceAccountOrganizationReachCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<GrantServiceAccountOrganizationReachCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    [Operation<RevokeServiceAccountOrganizationReachCommand>]
    public static Task<ServiceAccountPayload> RevokeServiceAccountOrganizationReachAsync(
        RevokeServiceAccountOrganizationReachCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RevokeServiceAccountOrganizationReachCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ServiceAccountPayload.Of, ServiceAccountPayload.Refused);

    private static async Task<ServiceAccountModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetServiceAccountByIdQuery, ServiceAccountModel?>(
            new GetServiceAccountByIdQuery(id), cancellationToken);
}

public sealed record ServiceAccountCredentialPayload(ServiceAccountCredential? ServiceAccountCredential, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ServiceAccountCredentialPayload Of(ServiceAccountCredential serviceAccountCredential) => new(serviceAccountCredential, []);

    internal static ServiceAccountCredentialPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record ServiceAccountPayload(ServiceAccountModel? ServiceAccount, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ServiceAccountPayload Of(ServiceAccountModel? serviceAccount) => new(serviceAccount, []);

    internal static ServiceAccountPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
