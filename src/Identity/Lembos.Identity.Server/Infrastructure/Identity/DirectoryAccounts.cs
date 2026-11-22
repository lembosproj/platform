using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Creating the account a directory member signs in with, as the sync does and as their own sign-in does (ADR010).
/// </summary>
/// <remarks>
/// One place, because the two must make the same account: one the guards key on as directory-sourced, linked by the
/// login the next sync matches it by. An account the sign-in made differently would be provisioned again by the sync,
/// or would escape the guards on unlinking and passwords.
/// </remarks>
internal static class DirectoryAccounts
{
    /// <summary>
    /// A new account for the member <paramref name="login"/> names, linked to it, or why there is none.
    /// </summary>
    /// <param name="owed">
    /// Work owed for the new account. It is staged on <paramref name="context"/> before the link is saved, so it
    /// commits with the save that completes the account, and nothing is owed for an account rolled back.
    /// </param>
    public static async Task<(ApplicationUser? Account, string? Failure)> CreateAsync(
        UserManager<ApplicationUser> userManager,
        UserLoginInfo login,
        string email,
        string displayName,
        ILogger logger,
        ApplicationDbContext? context = null,
        Func<ApplicationUser, WorkflowTrigger>? owed = null)
    {
        var account = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = email,
            Email = email,
            DisplayName = displayName,
            // The directory is the proof. A member of the org has already been verified by whoever
            // administers it, which is a stronger assertion than a confirmation link to the same address.
            EmailConfirmed = true,
            Status = UserStatus.Active,
            Type = AccountType.Human,

            // Stamped here and never cleared. This is what the unlink and password guards key on — not the
            // presence of the external login below, which is precisely what an attacker or a confused user
            // would remove.
            DirectoryProvider = login.LoginProvider
        };

        var created = await userManager.CreateAsync(account);
        if (!created.Succeeded)
        {
            logger.LogError("Could not provision {Email}: {Errors}",
                email, string.Join("; ", created.Errors.Select(error => error.Description)));

            return (null, "The account could not be created.");
        }

        var trigger = owed is null ? null : owed(account);
        if (trigger is not null)
            context!.WorkflowTriggers.Add(trigger);

        var linked = await userManager.AddLoginAsync(account, login);
        if (!linked.Succeeded)
        {
            if (trigger is not null)
                context!.Entry(trigger).State = EntityState.Detached;

            // Rolled back rather than left behind. An account with no external login cannot be signed into
            // and would not be matched by the next sync either, so it would be provisioned again forever.
            await userManager.DeleteAsync(account);

            logger.LogError("Could not link {Provider}/{ExternalId}: {Errors}",
                login.LoginProvider, login.ProviderKey,
                string.Join("; ", linked.Errors.Select(error => error.Description)));

            return (null, "The external login could not be linked.");
        }

        logger.LogInformation("Provisioned {AccountId} for {Provider}/{ExternalId}.",
            account.Id, login.LoginProvider, login.ProviderKey);

        return (account, null);
    }
}
