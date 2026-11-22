using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

[ObjectType<InstanceSpecModel>]
public static partial class InstanceSpecNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] InstanceSpecModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(subject.OwnerId, cancellationToken);

    /// <summary>Every version of this spec, in ordinal order of the version tag.</summary>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<IReadOnlyList<InstanceSpecVersionDto>> GetVersionsAsync(
        [Parent] InstanceSpecModel subject,
        IVersionsByInstanceSpecIdDataLoader versionsByInstanceSpecId,
        CancellationToken cancellationToken) =>
        await versionsByInstanceSpecId.LoadAsync(subject.Id, cancellationToken) ?? [];

    /// <summary>The version that anything resolving this spec gets. A draft is never effective.</summary>
    /// <remarks>
    /// Picked by the flag the read store sets from <c>InstanceSpec.EffectiveVersion</c>, not recomputed here (see
    /// ADR009).
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<InstanceSpecVersionDto?> GetEffectiveVersionAsync(
        [Parent] InstanceSpecModel subject,
        IVersionsByInstanceSpecIdDataLoader versionsByInstanceSpecId,
        CancellationToken cancellationToken)
    {
        var versions = await versionsByInstanceSpecId.LoadAsync(subject.Id, cancellationToken) ?? [];
        return versions.FirstOrDefault(version => version.IsEffective);
    }

    /// <summary>
    /// What a release is asked now at the entry gate of each environment that a version of this spec runs in: the
    /// promotion-time policies that apply there, a freeze, and the subject's releases suspended there (ADR015). One
    /// reading serves every version, because what a gate asks depends only on the subject and the environment.
    /// </summary>
    [Operation<GetInstanceSpecEntryGatesQuery>]
    public static async Task<IReadOnlyList<EntryGateDto>> GetEntryGatesAsync(
        [Parent] InstanceSpecModel subject,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecEntryGatesQuery, IReadOnlyList<EntryGateDto>>(
            new GetInstanceSpecEntryGatesQuery(subject.Id), cancellationToken);
}
