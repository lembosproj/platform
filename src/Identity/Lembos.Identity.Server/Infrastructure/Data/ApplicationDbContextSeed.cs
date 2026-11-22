using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.ServiceDefaults.Data;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Infrastructure.Data;

internal class ApplicationDbContextSeed : IDbSeeder<ApplicationDbContext>
{
    public async Task SeedAsync(ApplicationDbContext context, IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var logger = services.GetRequiredService<ILogger<ApplicationDbContextSeed>>();
        var options = services.GetRequiredService<IOptions<IdentityServerConfig>>();
        var corsOptions = services.GetRequiredService<IOptions<CorsOptions>>();

        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        // ── Seed built-in platform roles with permission claims ──
        // First, because everything after this assigns them. The OpenID Connect seeder creates service
        // accounts and grants them their configured roles, and AddToRolesAsync throws outright when a role
        // does not exist — so on a fresh database the wrong order does not degrade, it stops the host.
        await SeedPlatformRolesAsync(roleManager, context, logger);

        // Applications and scopes come from configuration and are reconciled against what is stored, so a
        // client moving host is a settings change rather than a code change.
        await services.GetRequiredService<OpenIdConnectSeeder>()
            .SeedAsync(options.Value, corsOptions.Value, cancellationToken);

        // People only. The question this asks is "has anybody been set up yet", and a seeded service account
        // is not an answer to it — counting one would leave a deployment with no administrator and no sign
        // that it skipped creating one.
        if (!userManager.Users.Any(user => user.Type == AccountType.Human))
        {
            var initAdminUserEmail = options.Value.Identity.DefaultAdmin.Email;
            var initAdminUserPass = options.Value.Identity.DefaultAdmin.Password;

            if (string.IsNullOrWhiteSpace(initAdminUserEmail) || string.IsNullOrWhiteSpace(initAdminUserPass))
            {
                logger.LogInformation(
                    "No default admin configured (Identity:DefaultAdmin). Skipping initial admin seed.");
            }
            else
            {
                var createResult = await userManager.CreateAsync(
                    new ApplicationUser
                    {
                        Id = GlobalAdminUser.Id,
                        DisplayName = GlobalAdminUser.Name,
                        UserName = initAdminUserEmail,
                        Email = initAdminUserEmail,
                        EmailConfirmed = true,
                        Status = UserStatus.Active
                    }, initAdminUserPass);

                if (!createResult.Succeeded)
                {
                    logger.LogWarning("Failed to create initial administrator account: {Errors}",
                        string.Join(',', createResult.Errors.Select(e => e.Description)));
                }
            }
        }

        // Seed admin user role assignment
        var adminUser = await userManager.FindByIdAsync(GlobalAdminUser.Id.ToString());
        if (adminUser is not null)
        {
            // Assign admin user to Administrator role
            if (!await userManager.IsInRoleAsync(adminUser, "Administrator"))
                await userManager.AddToRoleAsync(adminUser, "Administrator");

            logger.LogInformation("Admin user role claims seeded");
        }

    }

    /// <summary>
    /// Seeds the built-in Identity roles with their permission claims, from the one declaration in
    /// <see cref="BuiltInRoles.All"/>. The Orchestrator seeds the same list into its own store, under the
    /// same reserved ids.
    /// </summary>
    private static async Task SeedPlatformRolesAsync(
        RoleManager<IdentityRole<Guid>> roleManager,
        ApplicationDbContext context,
        ILogger logger)
    {
        // The one declaration in Core, rather than a copy of the list. It was a local tuple array naming all
        // five, which is a second place for the set to be stated — and the Orchestrator, seeding the same
        // roles into its own store, would have needed a third.
        //
        // IsAdministrator is true for exactly one of them. It grants the blanket "admin" claim, which is why
        // the platform's own roles do not carry it despite being the platform's own: the Provisioner and the
        // Reconciler are deliberately measured by their permission lists.
        // Through the same reconciler the admin surface uses when a role is re-scoped at runtime. Seeding and
        // syncing are the same operation — a role exists under a known id and carries exactly a given set of
        // claims — and writing it twice would let a seeded role and a synced role disagree about what
        // "exactly" means. This was the second copy.
        foreach (var (id, name, _, permissions, isAdmin) in BuiltInRoles.All)
        {
            var (role, failure) = await RoleSynchronizer.ApplyAsync(
                roleManager, context, id, name, [.. permissions.Select(permission => permission.ToString())], isAdmin);

            if (role is null)
            {
                logger.LogWarning("Failed to seed role {RoleName}: {Errors}",
                    name, string.Join(", ", (failure?.Errors ?? []).Select(error => error.Description)));
            }
        }

        logger.LogInformation("Built-in platform roles seeded: {Roles}.",
            string.Join(", ", BuiltInRoles.All.Select(role => role.Name)));
    }
}
