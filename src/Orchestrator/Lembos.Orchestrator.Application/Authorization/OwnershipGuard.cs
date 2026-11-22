using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Authorization;

/// <summary>
/// Resolves the principal's reach and the owning group's ancestor chain, then asks
/// <see cref="OwnershipAuthority"/> whether the two intersect.
/// </summary>
/// <remarks>
/// Both halves are fetched here, in the Application layer, because a domain service must stay stateless and free of
/// repositories. <c>OwnershipAuthority</c> decides. It does not fetch.
/// <para>
/// The principal's half comes from the Orchestrator's own tables, not from a token claim, for the reasons on
/// <see cref="IPrincipalReachStore"/>. The groups of the two types of principal have different meanings, but they are
/// compared in the same way. A person's groups are memberships. A machine's groups are granted subtrees.
/// </para>
/// </remarks>
public sealed class OwnershipGuard(ICurrentPrincipalReach reach, IGroupReader groups, IRefusalNames names)
    : IOwnershipGuard
{
    public ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        string entityDescription,
        CancellationToken cancellationToken = default) =>
        EnsureAsync(ownerGroupId, _ => ValueTask.FromResult(entityDescription), cancellationToken);

    public ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        EntityRef entity,
        Func<string, string>? describe = null,
        CancellationToken cancellationToken = default) =>
        EnsureAsync(ownerGroupId, async token =>
        {
            var name = await names.EntityAsync(entity, token) ?? entity.ToString();
            return describe is null ? name : describe(name);
        }, cancellationToken);

    public async ValueTask<bool> ReachesAsync(Guid ownerGroupId, CancellationToken cancellationToken = default)
    {
        // The one answer, asked without the name a refusal would carry: nothing is named on the way out.
        try
        {
            await EnsureAsync(ownerGroupId, _ => ValueTask.FromResult(string.Empty), cancellationToken);
            return true;
        }
        catch (ForbiddenException)
        {
            return false;
        }
    }

    private async ValueTask EnsureAsync(
        Guid ownerGroupId,
        Func<CancellationToken, ValueTask<string>> describe,
        CancellationToken cancellationToken)
    {
        var resolved = await reach.ResolveAsync(cancellationToken);

        // Checked before the ancestor walk, not after: the platform's own principal reaches every owner, so
        // resolving a chain to intersect against would be a query whose result cannot change the answer.
        if (resolved.IsUnbounded)
            return;

        var ancestorIds = await groups.GetAncestorIdsAsync(ownerGroupId, cancellationToken);

        // Every constraint, not the first: on a delegated request that is the person and the machine acting for
        // them, and ADR006 requires both to reach the entity. One chain serves both, because what differs
        // between them is which groups they hold, not what they are held against.
        foreach (var constraint in resolved.Constraints)
        {
            bool reaches;

            try
            {
                reaches = OwnershipAuthority.Reaches(constraint.GroupIds, ownerGroupId, ancestorIds);
            }
            catch (OrchestratorDomainException exception)
            {
                // Reach is an authorization answer, not a broken invariant: surfacing it as a domain
                // exception would have the transport report 400 for what is a 403.
                throw new ForbiddenException(exception.Message);
            }

            if (reaches)
                continue;

            // Named only now, on the way out: see IRefusalNames for why not up front.
            var who = constraint.PrincipalId is { } principalId
                ? await names.PrincipalAsync(principalId, cancellationToken)
                : null;

            throw new ForbiddenException(OwnershipAuthority.Refusal(who, await describe(cancellationToken)));
        }
    }
}
