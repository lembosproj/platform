using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class NotificationAudienceResolver(OrchestratorDbContext context, IGroupReader groups) : INotificationAudienceResolver
{
    public async Task<IReadOnlyList<IReadOnlyList<Addressee>>> GetMembersUpwardAsync(
        Guid groupId,
        CancellationToken ct = default)
    {
        var levels = await groups.GetAncestorIdsAsync(groupId, ct);

        // One read for every level, then sorted into them: a person in two of the groups is addressed at the nearer.
        var members = await context.Users.AsNoTracking()
            .Where(user => user.Status == PrincipalStatus.Active && user.Groups.Any(group => levels.Contains(group.Id)))
            .Include(user => user.Roles)
            .Include(user => user.Groups.Where(group => levels.Contains(group.Id)))
            .AsSplitQuery()
            .ToListAsync(ct);

        var placed = new HashSet<Guid>();

        return
        [
            .. levels.Select(level => (IReadOnlyList<Addressee>)
            [
                .. members
                    .Where(user => user.Groups.Any(group => group.Id == level) && placed.Add(user.Id))
                    .Select(user => new Addressee(user.Id, user.EffectivePermissions))
            ])
        ];
    }

    public async Task<Addressee?> GetPersonAsync(Guid principalId, CancellationToken ct = default)
    {
        var user = await context.Users.AsNoTracking()
            .Include(candidate => candidate.Roles)
            .FirstOrDefaultAsync(candidate => candidate.Id == principalId && candidate.Status == PrincipalStatus.Active, ct);

        return user is null ? null : new Addressee(user.Id, user.EffectivePermissions);
    }
}
