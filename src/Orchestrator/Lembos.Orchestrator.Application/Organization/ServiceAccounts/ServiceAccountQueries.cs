using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Organization.ServiceAccounts;

// ── Read models ──

/// <summary>A role seen through a service account's assignment of it.</summary>
public sealed record ServiceAccountRoleDto(Guid Id, string Name, bool IsBuiltIn);

/// <summary>A Group whose subtree this account has been granted reach over.</summary>
public sealed record ServiceAccountScopeDto(Guid GroupId, string? GroupName);

/// <summary>
/// One machine principal, with everything needed to answer "what can this thing do, and where".
/// <para>
/// Roles and scopes are join tables, so the schema's <c>ServiceAccount</c> type reads them as batched fields. A scope
/// <em>count</em> has its own batch, so a list of accounts never loads the grants.
/// </para>
/// </summary>
/// <param name="HasUnboundedReach">
/// Reaches every owner, whatever the scope grant says. True only for the platform's own principal. It is the only
/// authorization bypass, so it is shown and not hidden.
/// </param>
/// <param name="ReachesWholeOrganization">
/// Reaches every group, including ones created after the grant, and not only its granted subtrees. It is the default
/// for the platform's own background machines, and it can be revoked.
/// </param>
/// <param name="RequiresDelegation">
/// May act only on behalf of a user: an agent, not a standalone integration. Such an account cannot get a token of its
/// own at all.
/// </param>
/// <param name="ClientId">The OAuth client it authenticates as. Null only for the platform's own principal.</param>
/// <param name="OwnerGroupId">The team an account created at runtime serves. Null for a declared one.</param>
/// <param name="IsDeclared">
/// Declared by the platform and reconciled on every start, not created by a team. It decides which commands a page may
/// offer, because a declared account can change only where it reaches.
/// </param>
/// <param name="AwaitsProvisioning">
/// The key set has changed since Identity last confirmed holding it. So a token request signed with the new key is
/// refused until the sync completes, which usually takes seconds.
/// </param>
/// <param name="Keys">
/// The public keys it signs with. This holds only identifiers and algorithms. Identity holds the key material and
/// verifies with it.
/// </param>
/// <param name="CredentialIssuedAt">When the key set last changed. Null for a declared account.</param>
/// <param name="ProvisionedAt">When Identity last confirmed that it holds the key set.</param>
public sealed record ServiceAccountModel(
    Guid Id,
    string Name,
    string? Description,
    PrincipalStatus Status,
    bool HasUnboundedReach,
    bool ReachesWholeOrganization,
    bool RequiresDelegation,
    string? ClientId,
    Guid? OwnerGroupId,
    bool IsDeclared,
    IReadOnlyList<ServiceAccountKeyDto> Keys,
    bool AwaitsProvisioning,
    DateTimeOffset? CredentialIssuedAt,
    DateTimeOffset? ProvisionedAt,
    AuditDto Audit);

/// <summary>A key as a page shows it: its id, its algorithm, and when it was added. Never the key material.</summary>
public sealed record ServiceAccountKeyDto(string KeyId, string Algorithm, DateTimeOffset AddedAt);

/// <summary>A key as the sync carries it to Identity: the public half, which is what verifies an assertion.</summary>
public sealed record ServiceAccountSyncKeyDto(string KeyId, string PublicKey);

/// <summary>A role as the sync carries it to Identity, with everything it grants.</summary>
public sealed record ServiceAccountSyncRoleDto(
    Guid Id,
    string Name,
    RoleStatus Status,
    IReadOnlyList<string> Permissions);

/// <summary>
/// Everything Identity holds a copy of about a machine, as the Orchestrator holds it.
/// </summary>
/// <param name="Keys">The whole key set. It is public material, and every sync carries it.</param>
/// <param name="AwaitsProvisioning">Whether the sync owes a confirmation once Identity has what it carried.</param>
/// <param name="CredentialIssuedAt">
/// The stamp that the sync confirms with, so that confirming this set cannot mark a set changed after it as held.
/// </param>
public sealed record ServiceAccountSyncModel(
    Guid Id,
    string Name,
    string ClientId,
    PrincipalStatus Status,
    bool RequiresDelegation,
    bool IsDeclared,
    IReadOnlyList<ServiceAccountSyncRoleDto> Roles,
    IReadOnlyList<ServiceAccountSyncKeyDto> Keys,
    bool AwaitsProvisioning,
    DateTimeOffset? CredentialIssuedAt);

// ── Read store ──

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IServiceAccountReadStore
{
    Task<ServiceAccountModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<ServiceAccountModel>> ListAsync(
        ListServiceAccountsQuery query,
        CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<ServiceAccountModel>> ListPageAsync(
        ListServiceAccountsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field resolving an account per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ServiceAccountModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>Every permission the account holds, unioned across its active roles.</summary>
    Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid accountId, CancellationToken ct = default);

    Task<ILookup<Guid, ServiceAccountRoleDto>> GetRolesForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default);

    Task<ILookup<Guid, ServiceAccountScopeDto>> GetScopesForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, int>> GetScopeCountsForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default);

    /// <summary>The account as the sync carries it to Identity, roles and keys included.</summary>
    Task<ServiceAccountSyncModel?> GetForSyncAsync(Guid id, CancellationToken ct = default);
}

// ── Queries ──

/// <summary>One machine principal.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsRead)]
public sealed record GetServiceAccountByIdQuery(Guid Id)
    : IQuery<GetServiceAccountByIdQuery, ServiceAccountModel?>;

internal sealed class GetServiceAccountByIdQueryHandler(IServiceAccountReadStore store)
    : IRequestHandler<GetServiceAccountByIdQuery, ValueTask<ServiceAccountModel?>>
{
    public async ValueTask<ServiceAccountModel?> Handle(
        GetServiceAccountByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

/// <summary>
/// Every machine principal.
/// </summary>
/// <remarks>
/// Not filtered by default, so it does not hide the platform's own account. "Which machines can act here" is a question
/// asked during an incident. An answer that silently leaves out the most privileged principal is worse than no answer.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsRead)]
public sealed record ListServiceAccountsQuery(
    string? Search = null,
    string? Status = null,
    bool? RequiresDelegation = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize)
    : IQuery<ListServiceAccountsQuery, PagedResult<ServiceAccountModel>>;

internal sealed class ListServiceAccountsQueryHandler(IServiceAccountReadStore store)
    : IRequestHandler<ListServiceAccountsQuery, ValueTask<PagedResult<ServiceAccountModel>>>
{
    public async ValueTask<PagedResult<ServiceAccountModel>> Handle(
        ListServiceAccountsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListServiceAccountsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsRead)]
public sealed record ListServiceAccountsPageQuery(ListServiceAccountsQuery Filter, PagingArguments Paging)
    : IQuery<ListServiceAccountsPageQuery, Page<ServiceAccountModel>>;

internal sealed class ListServiceAccountsPageQueryHandler(IServiceAccountReadStore store)
    : IRequestHandler<ListServiceAccountsPageQuery, ValueTask<Page<ServiceAccountModel>>>
{
    public async ValueTask<Page<ServiceAccountModel>> Handle(
        ListServiceAccountsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// The permissions a service account holds: the union of the permissions of its active roles. This is the most it can
/// do. For a delegation-only account it is an upper limit, not the answer. When it acts for a person, it holds only the
/// permissions that are both in this list and in theirs (ADR006).
/// </summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsRead)]
public sealed record GetServiceAccountPermissionsQuery(Guid Id)
    : IQuery<GetServiceAccountPermissionsQuery, IReadOnlyList<string>>;

internal sealed class GetServiceAccountPermissionsQueryHandler(IServiceAccountReadStore store)
    : IRequestHandler<GetServiceAccountPermissionsQuery, ValueTask<IReadOnlyList<string>>>
{
    public async ValueTask<IReadOnlyList<string>> Handle(
        GetServiceAccountPermissionsQuery request,
        CancellationToken cancellationToken) =>
        await store.GetEffectivePermissionsAsync(request.Id, cancellationToken);
}

/// <summary>
/// An owned account as Identity must come to hold it, for the sync that carries it there.
/// </summary>
/// <remarks>
/// Only machines call it, under the permission that mints sign-in accounts. Nothing here is secret, because the keys
/// are public halves. But this read is what the one caller that writes Identity's accounts is built on, and a page has
/// no use for it.
/// <para>
/// Null for a declared account as well as for a missing one. Identity reconciles declared accounts from its own
/// configuration, and a sync that found one would have nothing it is allowed to write.
/// </para>
/// </remarks>
[RequiresPermission(InternalPermissionNames.Directory.Accounts)]
public sealed record GetServiceAccountForSyncQuery(Guid Id)
    : IQuery<GetServiceAccountForSyncQuery, ServiceAccountSyncModel?>;

internal sealed class GetServiceAccountForSyncQueryHandler(IServiceAccountReadStore store)
    : IRequestHandler<GetServiceAccountForSyncQuery, ValueTask<ServiceAccountSyncModel?>>
{
    public async ValueTask<ServiceAccountSyncModel?> Handle(
        GetServiceAccountForSyncQuery request,
        CancellationToken cancellationToken)
    {
        var account = await store.GetForSyncAsync(request.Id, cancellationToken);

        return account is null || account.IsDeclared ? null : account;
    }
}
