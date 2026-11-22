using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization;

/// <summary>
/// Decides whether a principal *reaches* a specific entity. This is the ownership layer of the three in ADR006, between
/// RBAC permissions and Governance policy.
/// </summary>
/// <remarks>
/// Reach inherits downward: the actor's group must be the owner or one of its ancestors. The caller reads the chain
/// and passes it in, because a domain service does not read persistence.
/// </remarks>
public static class OwnershipAuthority
{
    /// <summary>
    /// True when <paramref name="principalGroupIds"/> intersects <paramref name="ownerGroupAncestorIds"/>.
    /// </summary>
    /// <param name="principalGroupIds">Every group the acting principal belongs to, from <c>User.Groups</c>.</param>
    /// <param name="ownerGroupId">The entity's <c>OwnerId</c>. It is used only to check the chain.</param>
    /// <param name="ownerGroupAncestorIds">
    /// The owning group's ancestor chain <b>including the owning group itself</b>, from
    /// <c>IGroupRepository.GetAncestorIdsAsync</c>. A chain without the owner would deny the owner's own members, so
    /// this is checked.
    /// </param>
    public static bool Reaches(
        IReadOnlyCollection<Guid> principalGroupIds,
        Guid ownerGroupId,
        IReadOnlyCollection<Guid> ownerGroupAncestorIds)
    {
        ArgumentNullException.ThrowIfNull(principalGroupIds);
        ArgumentNullException.ThrowIfNull(ownerGroupAncestorIds);

        if (ownerGroupId == Guid.Empty)
            throw new OrchestratorDomainException("Owner group is required to evaluate reach.");
        if (!ownerGroupAncestorIds.Contains(ownerGroupId))
            throw new OrchestratorDomainException(
                "The owning group's ancestor chain must include the owning group itself.");

        if (principalGroupIds.Count == 0)
            return false;

        return ownerGroupAncestorIds.Intersect(principalGroupIds).Any();
    }

    /// <summary>
    /// <see cref="Reaches"/>, but it throws instead of returning false. It is for a command handler that treats a
    /// denial as exceptional.
    /// </summary>
    public static void EnsureReaches(
        IReadOnlyCollection<Guid> principalGroupIds,
        Guid ownerGroupId,
        IReadOnlyCollection<Guid> ownerGroupAncestorIds,
        string entityDescription)
    {
        if (!Reaches(principalGroupIds, ownerGroupId, ownerGroupAncestorIds))
            throw new OrchestratorDomainException(Refusal(null, entityDescription));
    }

    /// <summary>Why reach was refused, naming who was refused when that is known.</summary>
    /// <param name="principalName">The refused principal's name, or null to say "the acting principal".</param>
    public static string Refusal(string? principalName, string entityDescription) =>
        $"{principalName ?? "The acting principal"} does not own '{entityDescription}', " +
        "nor belong to a group above the group that does.";
}
