using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <param name="Permissions">
    /// What the role grants, whole. Sent with the membership because a role the Orchestrator has just created does not
    /// exist in Identity yet, and nobody can be put into a role that does not exist.
    /// </param>
    internal sealed record RoleDescriptor(
        Guid Id,
        string Name,
        IReadOnlyList<string> Permissions,
        bool IsAdmin = false);

    internal sealed record ReplaceRolesRequest(IReadOnlyList<RoleDescriptor> Roles);

    /// <summary>Makes the account hold exactly the roles named, creating or re-scoping each one on the way.</summary>
    /// <param name="concurrencyToken">
    /// The concurrency token of the Orchestrator's record of this person that the push was read at.
    /// </param>
    internal static async Task<IResult> ReplaceRolesAsync(
        Guid id,
        [FromBody] ReplaceRolesRequest request,
        [FromQuery] long? concurrencyToken,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] RoleManager<IdentityRole<Guid>> roleManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        var account = await userManager.FindByIdAsync(id.ToString());
        if (account is null)
            return Results.NotFound();

        if (account.Type is AccountType.Service)
            return Results.Problem("Service accounts are not managed through this endpoint.",
                statusCode: StatusCodes.Status409Conflict);

        // Before the roles are applied as well as before the membership: an overtaken push carries the roles as they
        // were defined when it read them, and applying those would re-scope a role back.
        if (IsOvertaken(account, concurrencyToken))
            return Overtaken(account, concurrencyToken, logger);

        var (wanted, refused) = await ApplyRolesAsync(
            id, request.Roles, roleManager, context, machineOnlyHolder: "a service account");

        if (refused is not null)
            return refused;

        // The membership is decided from what the account holds when it is written, so a sync racing another
        // compares against the roles the other one left rather than against the ones it read first.
        return await WithAccountAsync(id, userManager, context,
            member => HoldExactlyAsync(member, wanted, concurrencyToken, userManager, logger));
    }

    /// <summary>Creates or re-scopes every role named, and answers with the names the account is to hold.</summary>
    /// <remarks>
    /// Shared by the person's route and the machine's, so the rule is defined once: a role is applied before anybody is
    /// put into it, a built-in role is never re-scoped from here, and a machine-only role is refused for anyone the
    /// Orchestrator would refuse it for. <paramref name="machineOnlyHolder"/> names who may hold such a role instead:
    /// for a person, a service account; for a team's machine, only the platform's own.
    /// </remarks>
    private static async Task<(HashSet<string> Wanted, IResult? Refused)> ApplyRolesAsync(
        Guid id,
        IReadOnlyList<RoleDescriptor> roles,
        RoleManager<IdentityRole<Guid>> roleManager,
        ApplicationDbContext context,
        string machineOnlyHolder)
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var descriptor in roles)
        {
            // A built-in role is created if it is somehow missing, but never re-scoped from here.
            var permissions = RoleSynchronizer.IsBuiltIn(descriptor.Id)
                ? await PermissionsOf(roleManager, descriptor)
                : descriptor.Permissions;

            // Refused rather than applied and then withheld at issue time. Token issuance would keep the
            // permission out of a person's hands either way, but a caller told "done" would believe the
            // holder now held the role as it is written — and the Orchestrator refuses the assignment, so
            // reaching here means the two services disagree, which is worth a loud answer.
            if (permissions.Where(Permission.IsInternalValue).ToList() is [_, ..] machineOnly)
            {
                return (wanted, Results.Problem(
                    $"Role '{descriptor.Name}' grants {string.Join(", ", machineOnly)}, which only "
                    + $"{machineOnlyHolder} may hold.",
                    statusCode: StatusCodes.Status409Conflict));
            }

            var (role, failure) = await RoleSynchronizer.ApplyAsync(
                roleManager,
                context,
                descriptor.Id,
                descriptor.Name,
                permissions,
                descriptor.IsAdmin);

            if (role?.Name is null)
                return (wanted, Conflict(id, failure ?? IdentityResult.Failed(), $"apply role '{descriptor.Name}'"));

            wanted.Add(role.Name);
        }

        return (wanted, null);
    }

    /// <summary>Makes the account hold exactly <paramref name="wanted"/>, from what it holds now.</summary>
    private static async Task<IResult> HoldExactlyAsync(
        ApplicationUser member,
        HashSet<string> wanted,
        long? concurrencyToken,
        UserManager<ApplicationUser> userManager,
        ILogger logger)
    {
        // Again on the account as it is written, which another push may have moved on since the check above.
        if (IsOvertaken(member, concurrencyToken))
            return Overtaken(member, concurrencyToken, logger);

        // Carried by the first save below — granting and revoking each save the account — or saved on its own.
        var took = TakeConcurrencyToken(member, concurrencyToken);

        var held = await userManager.GetRolesAsync(member);
        var adding = wanted.Where(role => !held.Contains(role)).ToList();
        var removing = held.Where(role => !wanted.Contains(role)).ToList();

        // Already holding exactly these: nothing to write, and above all no new security stamp. An invitation link
        // and a password reset are signed with the stamp, so restamping an account whose roles did not move voided
        // the invitation of anybody synced after it was sent — added to a group, or given a role, in the same
        // breath as being invited — and the link answered "invalid".
        if (adding.Count == 0 && removing.Count == 0)
        {
            if (!took)
                return Results.NoContent();

            var recorded = await userManager.UpdateAsync(member);
            return recorded.Succeeded ? Results.NoContent() : Conflict(member.Id, recorded, "record the concurrency token of");
        }

        // Granted before revoked, deliberately. The two calls are not one transaction, so whichever runs
        // second may fail — and the two orders fail differently: revoke-then-grant can leave somebody holding
        // *less* than both the caller and this service believe, which for an administrator means nobody can
        // put it back. Grant-then-revoke can only ever leave somebody holding more, which the next sync
        // corrects and which no caller has to recover from by hand.
        //
        // A rival granting the same role first is not seen on the concurrency stamp: the membership row is written
        // ahead of the account in one save, so the second insert fails on the row's key before the stamp is
        // compared. It is the same race, and a fresh read finds the role held.
        IdentityResult added;
        try
        {
            added = await userManager.AddToRolesAsync(member, adding);
        }
        catch (DbUpdateException failure) when (failure.Entries.Any(entry => entry.Entity is IdentityUserRole<Guid>))
        {
            return new Clash(
                Results.Problem($"Could not add roles to {member.Id}.", statusCode: StatusCodes.Status409Conflict),
                failure);
        }

        if (!added.Succeeded)
            return Conflict(member.Id, added, "add roles");

        var removed = await userManager.RemoveFromRolesAsync(member, removing);
        if (!removed.Succeeded)
            return Conflict(member.Id, removed, "remove roles");

        // Every issued token is now stale about what this account may do. Introspection re-reads the roles,
        // so a bearer token is corrected on its next use, but the stamp is what invalidates anything cached
        // against the identity itself. Checked like the rest: unchecked, a lost race here reported roles
        // applied with every issued token still trusted.
        //
        // Not while the account is still invited. It has signed in nowhere, so nothing is cached against it, and the
        // stamp is what its invitation link is signed with: restamping voided the link of anybody whose roles changed
        // before they accepted, and the link answered "invalid".
        if (member.Status is not UserStatus.Invited)
        {
            var restamped = await userManager.UpdateSecurityStampAsync(member);
            if (!restamped.Succeeded)
                return Conflict(member.Id, restamped, "restamp");
        }

        logger.LogInformation("{AccountId} now holds {Roles}.",
            member.Id, wanted.Count is 0 ? "no roles" : string.Join(", ", wanted.Order()));

        return Results.NoContent();
    }

    /// <summary>Makes one role grant exactly what the Orchestrator says it grants.</summary>
    /// <remarks>
    /// Separate from the membership route because the trigger is different: this one fires when a role is
    /// re-scoped, which changes what every holder may do without any of them changing.
    /// </remarks>
    internal static async Task<IResult> SyncRoleAsync(
        Guid id,
        [FromBody] RoleDescriptor request,
        [FromServices] RoleManager<IdentityRole<Guid>> roleManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        if (RoleSynchronizer.IsBuiltIn(id))
        {
            // Refused rather than ignored. A caller that believed it had re-scoped Administrator and was
            // quietly told nothing would go on believing it.
            return Results.Problem(
                "Built-in roles carry the permission set the platform ships with and cannot be re-scoped.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var (role, failure) = await RoleSynchronizer.ApplyAsync(
            roleManager, context, id, request.Name, request.Permissions, request.IsAdmin);

        if (role is null)
            return Conflict(id, failure ?? IdentityResult.Failed(), "sync role");

        logger.LogInformation("Role {RoleName} now grants {Count} permission(s).",
            request.Name, request.Permissions.Count);

        return Results.NoContent();
    }

    /// <summary>The permissions a built-in role actually carries, ignoring whatever the caller sent.</summary>
    private static Task<IReadOnlyList<string>> PermissionsOf(
        RoleManager<IdentityRole<Guid>> roleManager, RoleDescriptor descriptor)
    {
        var builtIn = BuiltInRoles.All.Single(role => role.Id == descriptor.Id);

        return Task.FromResult<IReadOnlyList<string>>(
            [.. builtIn.Permissions.Select(permission => permission.ToString())]);
    }
}
