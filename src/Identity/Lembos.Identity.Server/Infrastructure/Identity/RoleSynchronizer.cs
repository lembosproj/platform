using System.Security.Claims;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Brings one role's name and permission claims into agreement with what the Orchestrator says they are.
/// </summary>
/// <remarks>
/// One definition for the seeder at startup and the admin surface at runtime, so a seeded role and a synced role
/// cannot disagree. Matched by <b>id</b> rather than by name: a role can be renamed in the Orchestrator, and a match by
/// name would leave the old role granting what it granted.
/// </remarks>
internal static class RoleSynchronizer
{
    private const int Attempts = 3;

    /// <summary>Creates or updates the role, then makes its claims exactly <paramref name="permissions"/>.</summary>
    /// <remarks>
    /// A role is re-scoped by an at-least-once sync, so two runs can write one role at the same moment. The loser's
    /// save is refused on the role's concurrency stamp, so it reads the role again and writes only what is still
    /// missing.
    /// <para>
    /// The retry forgets everything <paramref name="context"/> tracks, so a caller must hold nothing unsaved when it
    /// calls this. The seeder and both admin routes apply roles before they stage anything else.
    /// </para>
    /// </remarks>
    /// <returns>The role, or the failure that stopped it being written.</returns>
    public static async Task<(IdentityRole<Guid>? Role, IdentityResult? Failure)> ApplyAsync(
        RoleManager<IdentityRole<Guid>> roleManager,
        DbContext context,
        Guid id,
        string name,
        IReadOnlyCollection<string> permissions,
        bool isAdmin)
    {
        for (var tries = 1; ; tries++)
        {
            (IdentityRole<Guid>? Role, IdentityResult? Failure) outcome;

            try
            {
                outcome = await ApplyOnceAsync(roleManager, id, name, permissions, isAdmin);
            }
            catch (DbUpdateException) when (tries < Attempts)
            {
                // Two runs creating the same role: the second insert collides on its id, which Identity does not
                // turn into a result. The role exists now, so the next try finds it.
                outcome = (null, IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure()));
            }

            if (outcome.Failure is not { } failure || !LostARace(failure) || tries == Attempts)
                return outcome;

            // Forgotten whole: a claim staged by the losing write is still in the tracker, and keeping it would add
            // it a second time on the next try.
            context.ChangeTracker.Clear();
        }
    }

    private static bool LostARace(IdentityResult result) =>
        result.Errors.Any(error => error.Code is nameof(IdentityErrorDescriber.ConcurrencyFailure)
            or nameof(IdentityErrorDescriber.DuplicateRoleName));

    private static async Task<(IdentityRole<Guid>? Role, IdentityResult? Failure)> ApplyOnceAsync(
        RoleManager<IdentityRole<Guid>> roleManager,
        Guid id,
        string name,
        IReadOnlyCollection<string> permissions,
        bool isAdmin)
    {
        var role = await roleManager.FindByIdAsync(id.ToString());

        if (role is null)
        {
            role = new IdentityRole<Guid> { Id = id, Name = name };
            var created = await roleManager.CreateAsync(role);

            if (!created.Succeeded)
                return (null, created);
        }
        else if (!string.Equals(role.Name, name, StringComparison.Ordinal))
        {
            role.Name = name;
            var renamed = await roleManager.UpdateAsync(role);

            if (!renamed.Succeeded)
                return (null, renamed);
        }

        var existing = await roleManager.GetClaimsAsync(role);

        var held = existing
            .Where(claim => claim.Type == LembosClaims.Permission)
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);

        var wanted = permissions.ToHashSet(StringComparer.Ordinal);

        foreach (var granted in wanted.Where(permission => !held.Contains(permission)))
        {
            var added = await roleManager.AddClaimAsync(role, new Claim(LembosClaims.Permission, granted));
            if (!added.Succeeded)
                return (null, added);
        }

        // Removed as well as added. A sync that only ever grants would make revoking a permission impossible,
        // which is the half of the operation that actually matters.
        foreach (var revoked in held.Where(permission => !wanted.Contains(permission)))
        {
            var removed = await roleManager.RemoveClaimAsync(role, new Claim(LembosClaims.Permission, revoked));
            if (!removed.Succeeded)
                return (null, removed);
        }

        var carriesAdmin = existing.Any(claim =>
            claim is { Type: LembosClaims.Admin, Value: LembosClaims.AdminValue });

        var admin = new Claim(LembosClaims.Admin, LembosClaims.AdminValue);

        var adminChange = isAdmin switch
        {
            true when !carriesAdmin => await roleManager.AddClaimAsync(role, admin),
            false when carriesAdmin => await roleManager.RemoveClaimAsync(role, admin),
            _ => IdentityResult.Success
        };

        return adminChange.Succeeded ? (role, null) : (null, adminChange);
    }

    /// <summary>Whether a role id is one of the platform's own.</summary>
    /// <remarks>
    /// A sync must not re-scope a built-in role: the permissions Administrator carries are what let the seeded
    /// administrator recover the system.
    /// </remarks>
    public static bool IsBuiltIn(Guid roleId) => BuiltInRoles.All.Any(role => role.Id == roleId);
}
