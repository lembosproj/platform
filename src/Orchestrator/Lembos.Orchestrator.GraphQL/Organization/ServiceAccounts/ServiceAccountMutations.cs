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
    public static async Task<ServiceAccountCredential> CreateServiceAccountAsync(
        CreateServiceAccountCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CreateServiceAccountCommand, ServiceAccountCredential>(input, cancellationToken);

    [Operation<GenerateServiceAccountKeyCommand>]
    public static async Task<ServiceAccountCredential> GenerateServiceAccountKeyAsync(
        GenerateServiceAccountKeyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GenerateServiceAccountKeyCommand, ServiceAccountCredential>(input, cancellationToken);

    [Operation<AddServiceAccountKeyCommand>]
    public static async Task<ServiceAccountModel?> AddServiceAccountKeyAsync(
        AddServiceAccountKeyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddServiceAccountKeyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveServiceAccountKeyCommand>]
    public static async Task<ServiceAccountModel?> RemoveServiceAccountKeyAsync(
        RemoveServiceAccountKeyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveServiceAccountKeyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Returns the id alone, because the caller is the sync, which may not read the account.
    /// </summary>
    [Operation<ConfirmServiceAccountProvisionedCommand>]
    public static async Task<Guid> ConfirmServiceAccountProvisionedAsync(
        ConfirmServiceAccountProvisionedCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ConfirmServiceAccountProvisionedCommand, Guid>(input, cancellationToken);

    [Operation<AssignServiceAccountRoleCommand>]
    public static async Task<ServiceAccountModel?> AssignServiceAccountRoleAsync(
        AssignServiceAccountRoleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AssignServiceAccountRoleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveServiceAccountRoleCommand>]
    public static async Task<ServiceAccountModel?> RemoveServiceAccountRoleAsync(
        RemoveServiceAccountRoleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveServiceAccountRoleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ArchiveServiceAccountCommand>]
    public static async Task<ServiceAccountModel?> ArchiveServiceAccountAsync(
        ArchiveServiceAccountCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveServiceAccountCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreServiceAccountCommand>]
    public static async Task<ServiceAccountModel?> RestoreServiceAccountAsync(
        RestoreServiceAccountCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreServiceAccountCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    // ── Reach ──

    [Operation<GrantServiceAccountReachCommand>]
    public static async Task<ServiceAccountModel?> GrantServiceAccountReachAsync(
        GrantServiceAccountReachCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<GrantServiceAccountReachCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RevokeServiceAccountReachCommand>]
    public static async Task<ServiceAccountModel?> RevokeServiceAccountReachAsync(
        RevokeServiceAccountReachCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RevokeServiceAccountReachCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<GrantServiceAccountOrganizationReachCommand>]
    public static async Task<ServiceAccountModel?> GrantServiceAccountOrganizationReachAsync(
        GrantServiceAccountOrganizationReachCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<GrantServiceAccountOrganizationReachCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RevokeServiceAccountOrganizationReachCommand>]
    public static async Task<ServiceAccountModel?> RevokeServiceAccountOrganizationReachAsync(
        RevokeServiceAccountOrganizationReachCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RevokeServiceAccountOrganizationReachCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<ServiceAccountModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetServiceAccountByIdQuery, ServiceAccountModel?>(
            new GetServiceAccountByIdQuery(id), cancellationToken);
}
