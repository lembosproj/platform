using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Keeps a directory-sourced account tied to its directory.</summary>
/// <remarks>
/// For an account the directory owns, it refuses to detach the directory's login and to add a local credential (a
/// password or a new passkey), because either would cut the account loose from what decides whether the person still
/// works here. It also refuses to turn on a second factor. The rules sit on the <see cref="UserManager{TUser}"/>
/// rather than in the pages, because every caller passes through it, so a page added later inherits them.
/// </remarks>
internal sealed class DirectorySourcedUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger)
    : UserManager<ApplicationUser>(
        store, optionsAccessor, passwordHasher, userValidators, passwordValidators,
        keyNormalizer, errors, services, logger)
{
    /// <summary>Refuses to unlink the login that <em>is</em> the account's identity.</summary>
    /// <remarks>
    /// Without <c>(LoginProvider, ProviderKey)</c> the next sync no longer matches the person: it provisions a
    /// duplicate account and archives the original as a leaver. Only the directory's own provider is protected; any
    /// other external login is the user's to attach and detach.
    /// </remarks>
    public override async Task<IdentityResult> RemoveLoginAsync(
        ApplicationUser user,
        string loginProvider,
        string providerKey)
    {
        if (user.IsDirectorySourced
            && string.Equals(user.DirectoryProvider, loginProvider, StringComparison.Ordinal))
        {
            Logger.LogWarning(
                "Refused to unlink {Provider} from {AccountId}: the account is provisioned from that "
                + "directory, and the login is what identifies it there.", loginProvider, user.Id);

            return IdentityResult.Failed(new IdentityError
            {
                Code = "DirectoryLoginRequired",
                Description =
                    $"This account is managed through {loginProvider}, so that login cannot be removed. "
                    + "Access is granted and revoked in the directory."
            });
        }

        return await base.RemoveLoginAsync(user, loginProvider, providerKey);
    }

    /// <summary>Refuses to give a directory-sourced account a password.</summary>
    /// <remarks>
    /// A local credential would keep working after the person is removed from the organisation. Today a GitHub
    /// account's <c>users.noreply.github.com</c> address also stops a reset link, but a directory with real addresses,
    /// such as Entra, has no such accident.
    /// </remarks>
    public override async Task<IdentityResult> AddPasswordAsync(ApplicationUser user, string password)
    {
        if (RefusesLocalCredential(user, out var failure))
            return failure;

        return await base.AddPasswordAsync(user, password);
    }

    public override async Task<IdentityResult> ResetPasswordAsync(
        ApplicationUser user,
        string token,
        string newPassword)
    {
        if (RefusesLocalCredential(user, out var failure))
            return failure;

        return await base.ResetPasswordAsync(user, token, newPassword);
    }

    public override async Task<IdentityResult> ChangePasswordAsync(
        ApplicationUser user,
        string currentPassword,
        string newPassword)
    {
        if (RefusesLocalCredential(user, out var failure))
            return failure;

        return await base.ChangePasswordAsync(user, currentPassword, newPassword);
    }

    /// <summary>Refuses to register a passkey on a directory-sourced account.</summary>
    public override async Task<IdentityResult> AddOrUpdatePasskeyAsync(ApplicationUser user, UserPasskeyInfo passkey)
    {
        // Renaming an existing passkey goes through this same method, and refusing that would strand a
        // credential the account already holds under a name nobody can correct. Only a *new* one is refused.
        if (await GetPasskeyAsync(user, passkey.CredentialId) is null
            && RefusesLocalCredential(user, out var failure))
        {
            return failure;
        }

        return await base.AddOrUpdatePasskeyAsync(user, passkey);
    }

    /// <summary>Refuses to turn a second factor on for a directory-sourced account.</summary>
    /// <remarks>
    /// Such an account signs in at its provider, which skips this server's second factor, so one enrolled here would
    /// protect nothing. Turning one off stays allowed, so an account that somehow holds one can remove it.
    /// </remarks>
    public override async Task<IdentityResult> SetTwoFactorEnabledAsync(ApplicationUser user, bool enabled)
    {
        if (enabled && user.IsDirectorySourced)
        {
            Logger.LogWarning(
                "Refused to turn on a second factor for {AccountId}: the account signs in through {Provider}.",
                user.Id, user.DirectoryProvider);

            return IdentityResult.Failed(new IdentityError
            {
                Code = "DirectoryManagedAccount",
                Description =
                    $"This account signs in through {user.DirectoryProvider}, and its second factor is the one "
                    + $"{user.DirectoryProvider} asks for. One enrolled here would never be asked for."
            });
        }

        return await base.SetTwoFactorEnabledAsync(user, enabled);
    }

    private bool RefusesLocalCredential(ApplicationUser user, out IdentityResult failure)
    {
        if (!user.IsDirectorySourced)
        {
            failure = IdentityResult.Success;
            return false;
        }

        Logger.LogWarning(
            "Refused to set a password on {AccountId}: the account is provisioned from {Provider} and must "
            + "have no credential that outlives its membership.", user.Id, user.DirectoryProvider);

        failure = IdentityResult.Failed(new IdentityError
        {
            Code = "DirectoryManagedAccount",
            Description =
                $"This account signs in through {user.DirectoryProvider}. It cannot have a password, because "
                + "one would keep working after the directory removed the account."
        });

        return true;
    }
}
