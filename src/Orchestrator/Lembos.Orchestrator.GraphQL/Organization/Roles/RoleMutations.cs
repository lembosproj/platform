using DispatchR;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Roles;

/// <remarks>Most mutations return the role, re-read by the id in its input (see ADR009).</remarks>
[MutationType]
public static partial class RoleMutations
{
    [Operation<CreateRoleCommand>]
    public static async Task<RoleModel?> CreateRoleAsync(
        CreateRoleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateRoleCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<UpdateRoleNameCommand>]
    public static async Task<RoleModel?> UpdateRoleNameAsync(
        UpdateRoleNameCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateRoleNameCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateRoleDescriptionCommand>]
    public static async Task<RoleModel?> UpdateRoleDescriptionAsync(
        UpdateRoleDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateRoleDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceRolePermissionsCommand>]
    public static async Task<RoleModel?> ReplaceRolePermissionsAsync(
        ReplaceRolePermissionsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceRolePermissionsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<AddRolePermissionCommand>]
    public static async Task<RoleModel?> AddRolePermissionAsync(
        AddRolePermissionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddRolePermissionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveRolePermissionCommand>]
    public static async Task<RoleModel?> RemoveRolePermissionAsync(
        RemoveRolePermissionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveRolePermissionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the role out of service. An archived role grants nothing.</summary>
    [Operation<ArchiveRoleCommand>]
    public static async Task<RoleModel?> ArchiveRoleAsync(
        ArchiveRoleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveRoleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreRoleCommand>]
    public static async Task<RoleModel?> RestoreRoleAsync(
        RestoreRoleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreRoleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>The role sync's report that it carried the role. Returns the id alone.</summary>
    [Operation<ConfirmRoleAccessSyncedCommand>]
    public static async Task<Guid> ConfirmRoleAccessSyncedAsync(
        ConfirmRoleAccessSyncedCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ConfirmRoleAccessSyncedCommand, Guid>(input, cancellationToken);

    private static async Task<RoleModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetRoleByIdQuery, RoleModel?>(
            new GetRoleByIdQuery(id), cancellationToken);
}
