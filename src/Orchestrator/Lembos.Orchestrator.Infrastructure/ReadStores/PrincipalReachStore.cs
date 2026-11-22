using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores;

/// <summary>Reads the second authorization layer's input: the groups a principal's reach is derived from.</summary>
/// <remarks>
/// A person in at least one group, the common case, is answered by the first query alone. A machine, or a person in
/// no group, costs a second query. One query over <c>Principals</c> that reads the discriminator would make
/// authorization depend on the table-per-hierarchy mapping.
/// </remarks>
internal sealed class PrincipalReachStore(OrchestratorDbContext context) : IPrincipalReachStore
{
    public async Task<PrincipalReach> GetAsync(Guid principalId, CancellationToken cancellationToken = default)
    {
        // A person's reach is their membership. Groups are how people are organised, so this is the only
        // shape reach takes for a human principal.
        var groupIds = await context.Users.AsNoTracking()
            .Where(user => user.Id == principalId)
            .SelectMany(user => user.Groups.Select(group => group.Id))
            .ToListAsync(cancellationToken);

        if (groupIds.Count > 0)
            return new PrincipalReach(false, groupIds, principalId);

        // Either a machine, or a person who belongs to nothing. A machine is never a group member — it is
        // granted subtrees instead (ADR006) — so this is where the other type of grant is read.
        var machine = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .FirstOrDefaultAsync(account => account.Id == principalId, cancellationToken);

        return machine is null
            // A person in no group, or a principal that no longer exists. Both reach nothing owned, and the
            // ownership layer is the one that gets to say so — by name, where the row is still there.
            ? new PrincipalReach(false, [], principalId)
            // Organisation-wide reach is checked as the bypass is: there is no group set to intersect, because
            // it covers groups created after the grant as well. What sets it apart is the aggregate, where it
            // is a grant that can be revoked and the bypass is not.
            : new PrincipalReach(
                machine.HasUnboundedReach || machine.ReachesWholeOrganization, machine.ScopeGroupIds, principalId);
    }
}
