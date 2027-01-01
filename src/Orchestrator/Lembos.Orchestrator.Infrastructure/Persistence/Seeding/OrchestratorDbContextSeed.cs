using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Security;
using Lembos.ServiceDefaults.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>Seeds the principal the platform acts as.</summary>
/// <remarks>
/// Background work needs an author: <c>CreatedById</c> is a foreign key with <c>OnDelete(Restrict)</c>, so an insert
/// stamped with an id that has no row fails. Seeded here, not synchronised from Identity, because this principal is not
/// a person and has no account (ADR002).
/// </remarks>
internal sealed class OrchestratorDbContextSeed(
    PlatformSeedConfig platform,
    CredentialsConfig credentials,
    SampleDataSeeder sampleData,
    ILogger<OrchestratorDbContextSeed> logger)
    : IDbSeeder<OrchestratorDbContext>
{
    public async Task SeedAsync(
        OrchestratorDbContext context,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        await SeedPlatformPrincipalAsync(context, cancellationToken);

        await SeedServiceAccountsAsync(context, cancellationToken);

        // Before the administrator, because a principal's roles are assigned from these rows — so the
        // roles have to exist before there is anybody to hold one.
        await SeedBuiltInRolesAsync(context, cancellationToken);

        // After the roles, for the same reason as the administrator: an account's roles are assigned from them.
        await SeedServiceAccountRolesAsync(context, cancellationToken);

        await SeedAdministratorAsync(context, cancellationToken);

        // Before the guardrails and the placement rule, because both point at a Group through a
        // restricted foreign key — an owner that does not exist fails at the database.
        await SeedBuiltInGroupsAsync(context, cancellationToken);

        // After the groups, because a credential is owned by one — the Platform group unless its declaration names another.
        await InstallationCredentials.ReconcileAsync(context, credentials, logger, cancellationToken);

        await SeedBuiltInPoliciesAsync(context, cancellationToken);
        await SeedBuiltInPlacementRulesAsync(context, cancellationToken);

        // Documentation read before search was built has no index, and a search language changed since the last
        // start makes the index of every page wrong: both are indexed again from the store, with no repository read
        // again (ADR021). A start with nothing to do does nothing.
        var index = services.GetRequiredService<IDocumentationIndex>();
        await index.UseLanguageAsync(cancellationToken);

        if (await index.IndexMissingAsync(cancellationToken) > 0)
            await context.SaveChangesAsync(cancellationToken);

        // Last, and only when asked for. The sample organization is optional demonstration data, whereas
        // everything above is what the service cannot run without — so it is seeded after the principals it
        // records as its author, and its absence is never a failure.
        //
        // Chained here rather than registered as a second seeder because AddMigration takes one, and the
        // ordering between them is not incidental: CreatedById is a restricted foreign key, so a sample
        // component written before the platform principal exists fails at the database.
        await sampleData.SeedAsync(context, cancellationToken);
    }

    /// <summary>The group that owns what the platform seeds for itself.</summary>
    /// <remarks>
    /// Written once and then left alone, unlike the built-in roles: a group is editable, so an operator may keep a
    /// rename or a change of members. The bootstrap administrator is its first member, so they can change the
    /// guardrails and placement rules it owns (ADR006). They are added only with the group, so an operator who later
    /// removes them is not overruled.
    /// </remarks>
    private async Task SeedBuiltInGroupsAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        if (await context.Groups.AnyAsync(g => g.Id == BuiltInGroups.PlatformGroupId, cancellationToken))
            return;

        var group = Group.CreateSeeded(
            BuiltInGroups.PlatformGroupId,
            BuiltInGroups.PlatformGroupName,
            BuiltInGroups.PlatformGroupDescription,
            createdById: PlatformPrincipal.Id);

        // Seeded just before this, unless no administrator address was configured.
        if (await context.Users.FindAsync([GlobalAdminUser.Id], cancellationToken) is { } administrator)
            group.AddMember(administrator, PlatformPrincipal.Id);

        context.Groups.Add(group);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Seeded the {Name} group {GroupId}.",
            BuiltInGroups.PlatformGroupName, BuiltInGroups.PlatformGroupId);
    }

    /// <summary>The governance guardrails the platform ships with, each as a published initial version.</summary>
    /// <remarks>
    /// Written once rather than reconciled. Tightening a built-in guardrail is a versioned action an operator takes:
    /// the signed-artifact guard ships as Warn so that it can be raised to Enforce on purpose. A seeder that rewrote it
    /// would undo that on the next restart.
    /// </remarks>
    private async Task SeedBuiltInPoliciesAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        var existing = await context.Policies
            .Select(policy => policy.Id)
            .ToListAsync(cancellationToken);

        var missing = BuiltInPolicies.GetDefaults(BuiltInGroups.PlatformGroupId)
            .Where(declared => !existing.Contains(declared.Id))
            .ToList();

        if (missing.Count == 0)
            return;

        foreach (var declared in missing)
        {
            context.Policies.Add(declared.Materialize(createdById: PlatformPrincipal.Id));
            logger.LogInformation("Seeded the {Name} policy {PolicyId}.", declared.Name, declared.Id);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The default placement rule: a permissive floor that admits any workload to any environment.</summary>
    /// <remarks>
    /// A workload and environment pair that no rule covers is refused. Without this floor, nothing could be deployed on
    /// a fresh installation until somebody wrote a rule they had no way to know was needed. Its selectors are
    /// unrestricted and its priority is 0, and specificity is compared before priority, so any narrower rule outranks
    /// it.
    /// </remarks>
    private async Task SeedBuiltInPlacementRulesAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        var existing = await context.PlacementRules
            .Select(rule => rule.Id)
            .ToListAsync(cancellationToken);

        var missing = BuiltInPlacementRules.GetDefaults(BuiltInGroups.PlatformGroupId)
            .Where(declared => !existing.Contains(declared.Id))
            .ToList();

        if (missing.Count == 0)
            return;

        foreach (var declared in missing)
        {
            context.PlacementRules.Add(declared.Materialize(createdById: PlatformPrincipal.Id));
            logger.LogInformation(
                "Seeded the {Name} placement rule {RuleId}.", declared.Name, declared.Id);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The bootstrap administrator, under the id Identity seeds them with.</summary>
    /// <remarks>
    /// Without a matching principal, the administrator could sign in and then fail on the first write, because
    /// <c>CreatedById</c> is a foreign key. Seeded rather than onboarded, because the administrator has to configure
    /// the platform before any directory is connected.
    /// </remarks>
    private async Task SeedAdministratorAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        if (await context.Principals.AnyAsync(p => p.Id == GlobalAdminUser.Id, cancellationToken))
            return;

        // The address has to match the one Identity seeded, or the same person exists twice under two
        // identities — which is why the host hands over the same configuration value the app host supplies
        // to both, rather than it being repeated as a literal here.
        var email = platform.AdministratorEmail;

        if (string.IsNullOrWhiteSpace(email))
        {
            logger.LogWarning(
                "No Identity:DefaultAdmin:Email is configured, so the administrator principal was not "
                + "seeded. The administrator will be unable to write until one exists.");
            return;
        }

        var administrator = User.CreateSeeded(
            GlobalAdminUser.Id, GlobalAdminUser.Name, email, createdById: PlatformPrincipal.Id);

        // The role Identity seeds them with, recorded here as well. Identity's copy is what their token carries; this
        // one is what the platform asks when it decides who a workflow waits for or who is told something (ADR019), and
        // an administrator holding nothing here would be the one person never asked. Not synchronised back: the
        // platform's own principals never are (ADR007).
        if (await context.Roles.FindAsync([BuiltInRoles.AdministratorId], cancellationToken) is { } role)
            administrator.AssignRole(role, PlatformPrincipal.Id);

        context.Principals.Add(administrator);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Seeded the administrator principal {PrincipalId}.", GlobalAdminUser.Id);
    }

    /// <summary>The machine principals declared in configuration, under the ids Identity issues them.</summary>
    /// <remarks>
    /// A service account is the recorded author of what it writes, and <c>ActorId</c> is a foreign key, so without
    /// these rows its first write fails. The ids are reserved, not synchronised, because both services declare these
    /// accounts before either starts.
    /// </remarks>
    private async Task SeedServiceAccountsAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        foreach (var declared in BuiltInServiceAccounts.All)
        {
            if (await context.Principals.AnyAsync(p => p.Id == declared.Id, cancellationToken))
                continue;

            // Every field comes from the one declaration in Core, so this side cannot describe the account
            // differently from the side that issues its tokens.
            //
            // Authored by the platform, not by themselves: unlike the platform principal there is somebody
            // to credit, and "the platform created this integration" is the true answer.
            //
            // Its organisation-wide reach is set here, at creation, and nowhere else: unlike its roles, an
            // operator may narrow it, and reconciling it on every start would undo that.
            context.Principals.Add(new ServiceAccount(
                declared.Name,
                createdById: PlatformPrincipal.Id,
                description: declared.Description,
                requiresDelegation: declared.RequiresDelegation,
                id: declared.Id,
                reachesWholeOrganization: declared.ReachesWholeOrganization,
                clientId: declared.ClientId));

            logger.LogInformation("Seeded the {Name} service account principal {PrincipalId}.",
                declared.Name, declared.Id);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The roles the platform ships with, under the ids Identity seeds them with.</summary>
    /// <remarks>
    /// Seeded in both services because the copies answer different questions. Identity's copy issues the permission
    /// claims a token carries. This copy is what a user's roles are assigned from and what <c>effectivePermissions</c>
    /// is a union over.
    /// <para>
    /// The permission set is reconciled on every start, as Identity's seeder does with the same list. A built-in role
    /// refuses every command, so a copy that drifted from <see cref="BuiltInRoles"/> could not be corrected through the
    /// API.
    /// </para>
    /// </remarks>
    private async Task SeedBuiltInRolesAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        // Tracked rather than AsNoTracking: the reconciliation below mutates the ones that have drifted.
        var existing = await context.Roles
            .Where(role => role.IsBuiltIn)
            .ToDictionaryAsync(role => role.Id, cancellationToken);

        foreach (var declared in BuiltInRoles.All)
        {
            if (!existing.TryGetValue(declared.Id, out var role))
            {
                // CreateSeeded rather than the constructor: it takes the reserved id and lands the role
                // IsBuiltIn, which the constructor deliberately cannot do.
                context.Roles.Add(Role.CreateSeeded(
                    declared.Id, declared.Name, declared.Description, declared.Permissions,
                    createdById: PlatformPrincipal.Id));

                logger.LogInformation("Seeded the {Name} role {RoleId}.", declared.Name, declared.Id);
                continue;
            }

            // Set comparison rather than sequence comparison: the order a permission list is written in is
            // not part of what the role grants, and comparing sequences would rewrite every role whenever
            // somebody reordered the declaration.
            if (role.Permissions.ToHashSet().SetEquals(declared.Permissions))
                continue;

            role.ReplacePermissions(declared.Permissions, PlatformPrincipal.Id);

            logger.LogInformation(
                "Reconciled the {Name} role's permissions to the {Count} declared in BuiltInRoles.",
                declared.Name, declared.Permissions.Count);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Makes each built-in service account hold exactly the roles <see cref="BuiltInServiceAccounts"/> gives it.
    /// </summary>
    /// <remarks>
    /// Reconciled on every start, as the built-in roles' permissions are. Nothing assigns a service account's roles
    /// through the API, so the declaration is the only source.
    /// </remarks>
    private async Task SeedServiceAccountRolesAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        var ids = BuiltInServiceAccounts.All.Select(account => account.Id).ToList();

        var accounts = await context.Principals
            .OfType<ServiceAccount>()
            .Include(account => account.Roles)
            .Where(account => ids.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, cancellationToken);

        var roles = await context.Roles
            .Where(role => role.IsBuiltIn)
            .ToDictionaryAsync(role => role.Name, StringComparer.Ordinal, cancellationToken);

        foreach (var declared in BuiltInServiceAccounts.All)
        {
            if (!accounts.TryGetValue(declared.Id, out var account))
                continue;

            var wanted = declared.Roles.Select(name => roles[name]).ToList();

            foreach (var role in wanted.Where(role => account.Roles.All(held => held.Id != role.Id)))
            {
                account.AssignRole(role, PlatformPrincipal.Id);
                logger.LogInformation("Assigned {Role} to the {Account} service account.", role.Name, declared.Name);
            }

            foreach (var held in account.Roles.Where(held => wanted.All(role => role.Id != held.Id)).ToList())
            {
                account.RemoveRole(held.Id, PlatformPrincipal.Id);
                logger.LogInformation("Removed {Role} from the {Account} service account.", held.Name, declared.Name);
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedPlatformPrincipalAsync(
        OrchestratorDbContext context,
        CancellationToken cancellationToken)
    {
        if (await context.Principals.FirstOrDefaultAsync(p => p.Id == PlatformPrincipal.Id, cancellationToken) is { } seeded)
        {
            // Nobody can edit it, so an installation from before it had a description gets one here.
            if (seeded.Description != PlatformPrincipal.Description)
            {
                seeded.UpdateMetadata(PlatformPrincipal.Description, PlatformPrincipal.Id);
                await context.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        // A service account, not a user: the platform is a machine. Modelling it as a person would put it in
        // every list of people and give it an email address that nobody can receive mail at.
        //
        // It is its own author. The alternative is a null CreatedById on this one row, which would make the
        // very first principal the single exception to "every write has an author".
        var platform = ServiceAccount.CreatePlatform(
            PlatformPrincipal.Id, PlatformPrincipal.Name, PlatformPrincipal.Description);

        context.Principals.Add(platform);
        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Seeded the platform principal {PrincipalId}.", PlatformPrincipal.Id);
    }
}

/// <summary>What seeding needs from the host's configuration, and nothing else.</summary>
/// <param name="AdministratorEmail">
/// The bootstrap administrator's address: <c>Identity:DefaultAdmin:Email</c>, the value Identity seeds the same person
/// with. Null leaves the administrator unseeded, with a warning.
/// </param>
public sealed record PlatformSeedConfig(string? AdministratorEmail);
