using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>The flat permission set a principal's roles confer, and whether one of them is administrator.</summary>
/// <remarks>
/// One query over the role-claim table, because it is read on every token issued and every introspection, which the
/// Orchestrator makes once per request.
/// <para>
/// The one place the internal-permission rule is applied to a claim set (ADR006), so a person's token cannot carry an
/// internal permission whichever path minted it. A withheld permission logs a warning, because it means a person was
/// given such a role before the rule or around it.
/// </para>
/// </remarks>
internal sealed class PrincipalAuthority(ApplicationDbContext context, ILogger<PrincipalAuthority> logger)
{
    public async Task<(HashSet<string> Permissions, bool IsAdmin)> ResolveAsync(
        ApplicationUser user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        var claims = await (
                from membership in context.UserRoles
                join claim in context.RoleClaims on membership.RoleId equals claim.RoleId
                where membership.UserId == user.Id
                select new { claim.ClaimType, claim.ClaimValue })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        var isAdmin = false;

        foreach (var claim in claims)
        {
            if (claim.ClaimType == LembosClaims.Permission && claim.ClaimValue is { Length: > 0 } permission)
                permissions.Add(permission);
            else if (claim is { ClaimType: LembosClaims.Admin, ClaimValue: LembosClaims.AdminValue })
                isAdmin = true;
        }

        var withheld = MachineOnlyAuthority.WithholdFrom(user, permissions);

        if (withheld > 0)
        {
            logger.LogWarning(
                "Withheld {Count} internal permission(s) from person {Subject}; one of their roles grants "
                + "what only a service account may hold.", withheld, user.Id);
        }

        return (permissions, isAdmin);
    }
}
