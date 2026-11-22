using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

[ObjectType<PolicyModel>]
public static partial class PolicyNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] PolicyModel policy,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(policy.OwnerId, cancellationToken);

    /// <summary>Every version of this policy, oldest tag first.</summary>
    [FieldPermission(PermissionNames.GovernancePoliciesRead)]
    public static async Task<IReadOnlyList<PolicyVersionDto>> GetVersionsAsync(
        [Parent] PolicyModel policy,
        IVersionsByPolicyIdDataLoader versionsByPolicyId,
        CancellationToken cancellationToken) =>
        await versionsByPolicyId.LoadAsync(policy.Id, cancellationToken) ?? [];

    /// <summary>The version being enforced now, or null when none is.</summary>
    /// <remarks>
    /// Selected by the flag the read store set from <c>Policy.EffectiveVersion</c>, not worked out here. That property
    /// is null whenever the policy is not active, so a suspended policy has no effective version.
    /// </remarks>
    [FieldPermission(PermissionNames.GovernancePoliciesRead)]
    public static async Task<PolicyVersionDto?> GetEffectiveVersionAsync(
        [Parent] PolicyModel policy,
        IVersionsByPolicyIdDataLoader versionsByPolicyId,
        CancellationToken cancellationToken)
    {
        var versions = await versionsByPolicyId.LoadAsync(policy.Id, cancellationToken) ?? [];
        return versions.FirstOrDefault(version => version.IsEffective);
    }
}
