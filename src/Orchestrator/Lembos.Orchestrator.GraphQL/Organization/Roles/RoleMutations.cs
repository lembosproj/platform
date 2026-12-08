using DispatchR;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Roles;

/// <remarks>Most mutations' payloads hold the role, re-read by the id in its input (see ADR009).</remarks>
[MutationType]
public static partial class RoleMutations
{
    [Operation<CreateRoleCommand>]
    public static Task<RolePayload> CreateRoleAsync(
        CreateRoleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateRoleCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<UpdateRoleNameCommand>]
    public static Task<RolePayload> UpdateRoleNameAsync(
        UpdateRoleNameCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateRoleNameCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<UpdateRoleDescriptionCommand>]
    public static Task<RolePayload> UpdateRoleDescriptionAsync(
        UpdateRoleDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateRoleDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<ReplaceRolePermissionsCommand>]
    public static Task<RolePayload> ReplaceRolePermissionsAsync(
        ReplaceRolePermissionsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceRolePermissionsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<AddRolePermissionCommand>]
    public static Task<RolePayload> AddRolePermissionAsync(
        AddRolePermissionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddRolePermissionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<RemoveRolePermissionCommand>]
    public static Task<RolePayload> RemoveRolePermissionAsync(
        RemoveRolePermissionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveRolePermissionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    /// <summary>Takes the role out of service. An archived role grants nothing.</summary>
    [Operation<ArchiveRoleCommand>]
    public static Task<RolePayload> ArchiveRoleAsync(
        ArchiveRoleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveRoleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    [Operation<RestoreRoleCommand>]
    public static Task<RolePayload> RestoreRoleAsync(
        RestoreRoleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreRoleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, RolePayload.Of, RolePayload.Refused);

    /// <summary>The role sync's report that it carried the role. Returns the id alone.</summary>
    [Operation<ConfirmRoleAccessSyncedCommand>]
    public static Task<IdPayload> ConfirmRoleAccessSyncedAsync(
        ConfirmRoleAccessSyncedCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ConfirmRoleAccessSyncedCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    private static async Task<RoleModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetRoleByIdQuery, RoleModel?>(
            new GetRoleByIdQuery(id), cancellationToken);
}

public sealed record RolePayload(RoleModel? Role, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static RolePayload Of(RoleModel? role) => new(role, []);

    internal static RolePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
