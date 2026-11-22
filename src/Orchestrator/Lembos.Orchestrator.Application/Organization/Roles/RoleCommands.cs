using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.Roles;

internal static class RoleHandlers
{
    internal const string EntityType = "Role";

    internal static async ValueTask<Role> LoadWithPermissionsAsync(
        IRoleRepository repository,
        Guid id,
        CancellationToken ct) =>
        await repository.GetWithPermissionsAsync(id, ct) ?? throw new NotFoundException(EntityType, id);

    /// <summary>
    /// Resolves permission strings against the closed set. An unknown value is rejected and not stored. A role that
    /// grants a permission nothing checks looks configured but grants nothing. That is worse than an empty role,
    /// because someone believes the access was given.
    /// </summary>
    internal static IReadOnlyList<Permission> ToPermissions(IReadOnlyList<string>? values)
    {
        if (values is null or [])
            return [];

        return [.. values.Select(ToPermission)];
    }

    /// <summary>
    /// Resolves one permission string against the closed set, and refuses an internal one. A role that somebody builds
    /// uses only the public catalog. The platform's own machines hold internal permissions through their built-in
    /// roles. A role that grants an internal permission could be given to nobody: no person may hold it, and no service
    /// account except the platform's own (ADR006).
    /// </summary>
    internal static Permission ToPermission(string value)
    {
        if (!Permission.TryParse(value, out var permission))
            throw new OrchestratorDomainException($"'{value}' is not a known permission.");

        if (permission.IsInternal)
        {
            throw new OrchestratorDomainException(
                $"'{value}' is internal to the platform: only its own machines hold it, through their built-in roles.");
        }

        return permission;
    }

    /// <summary>
    /// Built-in roles are the platform's own guarantees. For example, the permission set of Administrator is what lets
    /// the seeded admin recover the system. Editing them is refused here and not in the aggregate, because this is an
    /// authorization decision, not an invariant.
    /// </summary>
    internal static void EnsureNotBuiltIn(Role role)
    {
        if (role.IsBuiltIn)
            throw new ForbiddenException($"Built-in role '{role.Name}' cannot be modified.");
    }
}

/// <param name="Permissions">
/// Permission strings in <c>scope:resource:action</c> form, for example <c>catalog:components:write</c>. They are
/// checked against the closed set. An unknown permission is rejected and not stored, because a role that grants a
/// permission nothing checks looks configured but grants nothing.
/// </param>
[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record CreateRoleCommand(
    string Name,
    string? Description = null,
    IReadOnlyList<string>? Permissions = null) : ICommand<CreateRoleCommand>;

internal sealed class CreateRoleCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<CreateRoleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        if (await repository.GetByNameAsync(request.Name, cancellationToken) is not null)
            throw new OrchestratorDomainException($"A role named '{request.Name}' already exists.");

        var role = new Role(
            request.Name,
            request.Description,
            RoleHandlers.ToPermissions(request.Permissions),
            principal.PrincipalId);

        repository.Add(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record UpdateRoleNameCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateRoleNameCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateRoleNameCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<UpdateRoleNameCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateRoleNameCommand request, CancellationToken cancellationToken)
    {
        var role = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(RoleHandlers.EntityType, request.Id);
        RoleHandlers.EnsureNotBuiltIn(role);

        var conflicting = await repository.GetByNameAsync(request.Name, cancellationToken);
        if (conflicting is not null && conflicting.Id != role.Id)
            throw new OrchestratorDomainException($"A role named '{request.Name}' already exists.");

        role.UpdateName(request.Name, principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record UpdateRoleDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateRoleDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateRoleDescriptionCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<UpdateRoleDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateRoleDescriptionCommand request, CancellationToken cancellationToken)
    {
        var role = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(RoleHandlers.EntityType, request.Id);
        RoleHandlers.EnsureNotBuiltIn(role);

        role.UpdateDescription(request.Description, principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record ReplaceRolePermissionsCommand(Guid Id, IReadOnlyList<string> Permissions)
    : ICommand<ReplaceRolePermissionsCommand>;

internal sealed class ReplaceRolePermissionsCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ReplaceRolePermissionsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ReplaceRolePermissionsCommand request, CancellationToken cancellationToken)
    {
        var role = await RoleHandlers.LoadWithPermissionsAsync(repository, request.Id, cancellationToken);
        RoleHandlers.EnsureNotBuiltIn(role);

        role.ReplacePermissions(RoleHandlers.ToPermissions(request.Permissions), principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record AddRolePermissionCommand(Guid Id, string Permission)
    : ICommand<AddRolePermissionCommand>;

internal sealed class AddRolePermissionCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<AddRolePermissionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddRolePermissionCommand request, CancellationToken cancellationToken)
    {
        var role = await RoleHandlers.LoadWithPermissionsAsync(repository, request.Id, cancellationToken);
        RoleHandlers.EnsureNotBuiltIn(role);

        role.AddPermission(RoleHandlers.ToPermission(request.Permission), principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record RemoveRolePermissionCommand(Guid Id, string Permission)
    : ICommand<RemoveRolePermissionCommand>;

internal sealed class RemoveRolePermissionCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RemoveRolePermissionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveRolePermissionCommand request, CancellationToken cancellationToken)
    {
        var role = await RoleHandlers.LoadWithPermissionsAsync(repository, request.Id, cancellationToken);
        RoleHandlers.EnsureNotBuiltIn(role);

        role.RemovePermission(RoleHandlers.ToPermission(request.Permission), principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record ArchiveRoleCommand(Guid Id) : ICommand<ArchiveRoleCommand>;

internal sealed class ArchiveRoleCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ArchiveRoleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveRoleCommand request, CancellationToken cancellationToken)
    {
        var role = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(RoleHandlers.EntityType, request.Id);
        RoleHandlers.EnsureNotBuiltIn(role);

        role.Archive(principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationRolesManage)]
public sealed record RestoreRoleCommand(Guid Id) : ICommand<RestoreRoleCommand>;

internal sealed class RestoreRoleCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RestoreRoleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreRoleCommand request, CancellationToken cancellationToken)
    {
        var role = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(RoleHandlers.EntityType, request.Id);

        role.Restore(principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}

/// <summary>
/// The role sync reports that it carried the role to Identity as the role was at <paramref name="ConcurrencyToken"/>.
/// </summary>
/// <remarks>Only machines send it. It is idempotent by state, like the confirmation for a person.</remarks>
[RequiresPermission(InternalPermissionNames.Directory.Accounts)]
public sealed record ConfirmRoleAccessSyncedCommand(Guid Id, long ConcurrencyToken) : ICommand<ConfirmRoleAccessSyncedCommand>;

internal sealed class ConfirmRoleAccessSyncedCommandHandler(
    IRoleRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ConfirmRoleAccessSyncedCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ConfirmRoleAccessSyncedCommand request, CancellationToken cancellationToken)
    {
        var role = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(RoleHandlers.EntityType, request.Id);

        role.ConfirmIdentitySynced(request.ConcurrencyToken, principal.PrincipalId);
        repository.Update(role);
        return role.Id;
    }
}
