using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>The rule that an administrator's password does not admit them on its own.</summary>
/// <remarks>
/// Asked through <see cref="ServiceAccountSignInManager"/> when a password, or a provider linked to a locally managed
/// account, is accepted, not on every request. An administrator without an authenticator is held in the framework's
/// two-factor state, which issues no session and reaches only enrolment, so nothing downstream needs to know the rule.
/// A session opened before the rule applied to it continues until it ends. A passkey sign-in and a directory-sourced
/// account are outside the rule (see <see cref="SecondFactorConfig"/>).
/// </remarks>
internal sealed class AdministratorSecondFactor(bool required)
{
    public bool Required { get; } = required;

    /// <summary>
    /// Whether this account's password must be followed by enrolling an authenticator before it signs in.
    /// </summary>
    public async Task<bool> MustEnrolAsync(UserManager<ApplicationUser> users, ApplicationUser user) =>
        Required
        && user is { Type: AccountType.Human, IsDirectorySourced: false }
        && !await users.GetTwoFactorEnabledAsync(user)
        && await users.IsInRoleAsync(user, BuiltInRoles.AdministratorName);
}
