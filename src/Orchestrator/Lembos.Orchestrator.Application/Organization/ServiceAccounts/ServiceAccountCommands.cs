using System.Security.Cryptography;
using System.Text;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.ServiceAccounts;

// Two types of machine (ADR006). The accounts the platform declares are reconciled from code and configuration
// on every start, and the only thing an operator changes about one is where it reaches. An account a team owns
// is created here, with a key pair minted here whose public half the sync carries to Identity; its roles, its
// status and its keys are this side's to change, and every one of those changes is a trigger for that sync.
//
// All of it gated on the organisation permission and not on the caller's own reach, as group membership is:
// whoever may manage service accounts already decides which machine serves which part of the estate.

internal static class ServiceAccountHandlers
{
    internal const string EntityType = "ServiceAccount";

    internal static async Task<ServiceAccount> LoadAsync(
        IServiceAccountRepository repository, Guid id, CancellationToken ct) =>
        await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);

    // The grant is an id, not a navigation, so nothing else would notice it naming a group that does not exist.
    internal static async Task RequireGroupAsync(IGroupRepository groups, Guid groupId, CancellationToken ct)
    {
        if (await groups.GetAsync(groupId, ct) is null)
            throw new NotFoundException("Group", groupId);
    }
}

// ── The credential ──

/// <summary>
/// What a team is handed once: the client id and, when the platform minted the pair, the private key. Never
/// stored in this shape and never shown again.
/// </summary>
/// <param name="PrivateKey">
/// The private half of a key pair minted here, PKCS#8 PEM. Null when the team supplied its own public key, in
/// which case it was never here to hand over.
/// </param>
/// <param name="KeyId">The id of the key this reply is about, for the page to name the file by.</param>
public sealed record ServiceAccountCredential(
    Guid Id,
    string ClientId,
    string? PrivateKey = null,
    string? KeyId = null);

/// <summary>How a client id and a key pair are minted.</summary>
internal static class ServiceAccountCredentials
{
    /// <summary>
    /// A key pair for a team that would rather download one than generate one.
    /// </summary>
    /// <remarks>
    /// RSA and not an elliptic curve. For RSA, the signature that a shell makes with <c>openssl dgst -sign</c> is
    /// already a JWS signature, but for ECDSA it is not. A CI job is the caller this exists for. The private half is
    /// returned once and then discarded. Only the public half is parsed and kept.
    /// </remarks>
    internal static (string PrivateKeyPem, string PublicKeyPem) MintKeyPair()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    /// <summary>
    /// A client id a person can recognise in a token log, made unique without a lookup.
    /// </summary>
    /// <remarks>
    /// The name's slug and a random suffix. The suffix keeps two teams' "github-actions" apart. It also stops an owned
    /// account from ever having the same client id as a declared one, because declared client ids have no suffix.
    /// </remarks>
    internal static string MintClientId(string name)
    {
        var slug = new StringBuilder();

        foreach (var character in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
                slug.Append(character);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }

        var stem = slug.ToString().Trim('-');
        if (stem.Length > 40) stem = stem[..40].TrimEnd('-');
        if (stem.Length == 0) stem = "service-account";

        return $"{stem}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}";
    }
}

/// <summary>
/// Creates a machine a team owns, and hands back the one copy of its private key.
/// </summary>
/// <remarks>
/// The private key is returned and not stored. After this reply the only copy is the caller's, and the platform keeps
/// only the public half. A caller that loses the reply rotates the key, which is the same action with the same answer.
/// A team that would rather generate its own pair sends the public key instead. It is handed nothing, because nothing
/// of theirs was ever here.
/// </remarks>
/// <param name="PublicKey">
/// The first public key, PEM-encoded, for a team that generated its own pair. When it is empty, the platform mints the
/// pair and the reply carries the private key once.
/// </param>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record CreateServiceAccountCommand(
    string Name,
    Guid OwnerGroupId,
    string? Description = null,
    IReadOnlyList<Guid>? RoleIds = null,
    string? PublicKey = null)
    : ICommand<CreateServiceAccountCommand, ServiceAccountCredential>;

internal sealed class CreateServiceAccountCommandHandler(
    IServiceAccountRepository repository,
    IGroupRepository groups,
    IRoleRepository roles,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<CreateServiceAccountCommand, ValueTask<ServiceAccountCredential>>
{
    public async ValueTask<ServiceAccountCredential> Handle(
        CreateServiceAccountCommand request, CancellationToken cancellationToken)
    {
        await ServiceAccountHandlers.RequireGroupAsync(groups, request.OwnerGroupId, cancellationToken);

        string? privateKey = null;
        var publicKey = request.PublicKey;

        if (string.IsNullOrWhiteSpace(publicKey))
            (privateKey, publicKey) = ServiceAccountCredentials.MintKeyPair();

        var key = ServiceAccountKey.Parse(publicKey, clock.GetUtcNow());

        var account = ServiceAccount.CreateOwned(
            request.Name,
            ServiceAccountCredentials.MintClientId(request.Name),
            request.OwnerGroupId,
            key,
            principal.PrincipalId,
            request.Description);

        foreach (var roleId in (request.RoleIds ?? []).Distinct())
        {
            var role = await roles.GetAsync(roleId, cancellationToken)
                ?? throw new NotFoundException("Role", roleId);

            account.AssignRole(role, principal.PrincipalId);
        }

        repository.Add(account);
        return new ServiceAccountCredential(account.Id, account.ClientId!, privateKey, key.KeyId);
    }
}

/// <summary>
/// Mints a key pair for a key account and hands back the private half once. The keys it already holds keep
/// verifying until they are removed, which is what makes this a rotation with overlap.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record GenerateServiceAccountKeyCommand(Guid Id)
    : ICommand<GenerateServiceAccountKeyCommand, ServiceAccountCredential>;

internal sealed class GenerateServiceAccountKeyCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<GenerateServiceAccountKeyCommand, ValueTask<ServiceAccountCredential>>
{
    public async ValueTask<ServiceAccountCredential> Handle(
        GenerateServiceAccountKeyCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        var (privateKey, publicKey) = ServiceAccountCredentials.MintKeyPair();
        var key = ServiceAccountKey.Parse(publicKey, clock.GetUtcNow());

        account.AddKey(key, principal.PrincipalId);
        repository.Update(account);
        return new ServiceAccountCredential(account.Id, account.ClientId!, PrivateKey: privateKey, KeyId: key.KeyId);
    }
}

/// <summary>
/// Lets a key account sign with one more key the team generated itself. The Portal mints keys instead; this
/// is for a team that keeps its private key where the platform never sees it.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record AddServiceAccountKeyCommand(Guid Id, string PublicKey) : ICommand<AddServiceAccountKeyCommand>;

internal sealed class AddServiceAccountKeyCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<AddServiceAccountKeyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddServiceAccountKeyCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.AddKey(ServiceAccountKey.Parse(request.PublicKey, clock.GetUtcNow()), principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>Stops a key verifying. The last key of an account in service is refused.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record RemoveServiceAccountKeyCommand(Guid Id, string KeyId) : ICommand<RemoveServiceAccountKeyCommand>;

internal sealed class RemoveServiceAccountKeyCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<RemoveServiceAccountKeyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveServiceAccountKeyCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.RemoveKey(request.KeyId, principal.PrincipalId, clock.GetUtcNow());
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>
/// Identity reports that it holds the key set stamped with <paramref name="CredentialIssuedAt"/>.
/// </summary>
/// <remarks>
/// Only machines send it, under the permission that mints sign-in accounts. The caller is the sync that carried the
/// keys across, and nothing else may say that a credential is in force. It is idempotent by state: a redelivery finds
/// nothing pending and changes nothing. It is keyed on the stamp, so confirming one set cannot mark a newer set as held
/// (see the aggregate).
/// </remarks>
[RequiresPermission(InternalPermissionNames.Directory.Accounts)]
public sealed record ConfirmServiceAccountProvisionedCommand(Guid Id, DateTimeOffset CredentialIssuedAt)
    : ICommand<ConfirmServiceAccountProvisionedCommand>;

internal sealed class ConfirmServiceAccountProvisionedCommandHandler(
    IServiceAccountRepository repository,
    TimeProvider clock) : IRequestHandler<ConfirmServiceAccountProvisionedCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ConfirmServiceAccountProvisionedCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.ConfirmProvisioned(request.CredentialIssuedAt, clock.GetUtcNow());
        repository.Update(account);
        return account.Id;
    }
}

// ── Roles and status ──

/// <summary>Gives an owned account a role. A role only the platform's own machines may hold is refused.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record AssignServiceAccountRoleCommand(Guid Id, Guid RoleId)
    : ICommand<AssignServiceAccountRoleCommand>;

internal sealed class AssignServiceAccountRoleCommandHandler(
    IServiceAccountRepository repository,
    IRoleRepository roles,
    ICurrentPrincipal principal) : IRequestHandler<AssignServiceAccountRoleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AssignServiceAccountRoleCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        // A declared account's roles are reconciled from code on every start; one given here would be taken
        // back by the next restart, after Identity had issued tokens carrying it.
        if (account.IsDeclared)
            throw new OrchestratorDomainException(
                $"'{account.Name}' is declared by the platform, and its roles with it.");

        var role = await roles.GetAsync(request.RoleId, cancellationToken)
            ?? throw new NotFoundException("Role", request.RoleId);

        account.AssignRole(role, principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record RemoveServiceAccountRoleCommand(Guid Id, Guid RoleId)
    : ICommand<RemoveServiceAccountRoleCommand>;

internal sealed class RemoveServiceAccountRoleCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RemoveServiceAccountRoleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveServiceAccountRoleCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        if (account.IsDeclared)
            throw new OrchestratorDomainException(
                $"'{account.Name}' is declared by the platform, and its roles with it.");

        account.RemoveRole(request.RoleId, principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>Takes an owned account out of service. Its tokens are revoked once the sync completes.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record ArchiveServiceAccountCommand(Guid Id) : ICommand<ArchiveServiceAccountCommand>;

internal sealed class ArchiveServiceAccountCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ArchiveServiceAccountCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveServiceAccountCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.Archive(principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record RestoreServiceAccountCommand(Guid Id) : ICommand<RestoreServiceAccountCommand>;

internal sealed class RestoreServiceAccountCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RestoreServiceAccountCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreServiceAccountCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.Restore(principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

// ── Reach ──

/// <summary>Lets a service account reach a group and everything beneath it.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record GrantServiceAccountReachCommand(Guid Id, Guid GroupId)
    : ICommand<GrantServiceAccountReachCommand>;

internal sealed class GrantServiceAccountReachCommandHandler(
    IServiceAccountRepository repository,
    IGroupRepository groups,
    ICurrentPrincipal principal) : IRequestHandler<GrantServiceAccountReachCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(GrantServiceAccountReachCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);
        await ServiceAccountHandlers.RequireGroupAsync(groups, request.GroupId, cancellationToken);

        account.GrantScope(request.GroupId, principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>Takes back a service account's reach over one group's subtree.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record RevokeServiceAccountReachCommand(Guid Id, Guid GroupId)
    : ICommand<RevokeServiceAccountReachCommand>;

internal sealed class RevokeServiceAccountReachCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RevokeServiceAccountReachCommand, ValueTask<Guid>>
{
    // No group check: a grant over a group that has since gone is exactly the one that should be removable.
    public async ValueTask<Guid> Handle(RevokeServiceAccountReachCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.RevokeScope(request.GroupId, principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>Lets a service account reach every group, including ones created later.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record GrantServiceAccountOrganizationReachCommand(Guid Id)
    : ICommand<GrantServiceAccountOrganizationReachCommand>;

internal sealed class GrantServiceAccountOrganizationReachCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<GrantServiceAccountOrganizationReachCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        GrantServiceAccountOrganizationReachCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.GrantOrganizationReach(principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}

/// <summary>Narrows a service account to the group subtrees it has been granted, which may be none.</summary>
[RequiresPermission(PermissionNames.OrganizationServiceAccountsManage)]
public sealed record RevokeServiceAccountOrganizationReachCommand(Guid Id)
    : ICommand<RevokeServiceAccountOrganizationReachCommand>;

internal sealed class RevokeServiceAccountOrganizationReachCommandHandler(
    IServiceAccountRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RevokeServiceAccountOrganizationReachCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RevokeServiceAccountOrganizationReachCommand request, CancellationToken cancellationToken)
    {
        var account = await ServiceAccountHandlers.LoadAsync(repository, request.Id, cancellationToken);

        account.RevokeOrganizationReach(principal.PrincipalId);
        repository.Update(account);
        return account.Id;
    }
}
