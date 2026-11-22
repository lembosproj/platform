using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

[ObjectType<BlueprintModel>]
public static partial class BlueprintNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] BlueprintModel blueprint,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(blueprint.OwnerId, cancellationToken);

    /// <summary>Every version of this blueprint, in ordinal order of the version tag.</summary>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<IReadOnlyList<BlueprintVersionDto>> GetVersionsAsync(
        [Parent] BlueprintModel blueprint,
        IVersionsByBlueprintIdDataLoader versionsByBlueprintId,
        CancellationToken cancellationToken) =>
        await versionsByBlueprintId.LoadAsync(blueprint.Id, cancellationToken) ?? [];

    /// <summary>The newest version that can run: published, available, and matching its digest.</summary>
    /// <remarks>
    /// Picked by the flag the read store sets from <c>Blueprint.LatestRunnable</c>, not by comparing tags here
    /// (see ADR009).
    /// </remarks>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<BlueprintVersionDto?> GetLatestRunnableVersionAsync(
        [Parent] BlueprintModel blueprint,
        IVersionsByBlueprintIdDataLoader versionsByBlueprintId,
        CancellationToken cancellationToken)
    {
        var versions = await versionsByBlueprintId.LoadAsync(blueprint.Id, cancellationToken) ?? [];
        return versions.FirstOrDefault(version => version.IsLatestRunnable);
    }
}
