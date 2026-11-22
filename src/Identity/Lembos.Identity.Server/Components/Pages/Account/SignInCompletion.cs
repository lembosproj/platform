using Lembos.Identity.Server.Components.Utils;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace Lembos.Identity.Server.Components.Pages.Account;

/// <summary>
/// What follows every interactive sign-in once the credentials are accepted, whichever page accepted them.
/// </summary>
/// <remarks>
/// The sign-in form, the second-factor step and enrolment each end a sign-in, and an invited administrator ends theirs
/// at enrolment. Activation on the form alone would leave that person signed in and still invited.
/// </remarks>
internal static class SignInCompletion
{
    /// <returns>Why the session was refused, or null when the person may continue.</returns>
    public static async Task<string?> CompleteAsync(
        HttpContext context,
        UserManager<ApplicationUser> users,
        IWorkflowTriggerWriter triggers,
        ApplicationUser? user,
        ILogger logger)
    {
        if (user is not null && user.Status == UserStatus.Invited)
        {
            // First successful sign-in — activate, and record that the Orchestrator owes an activation, in one
            // commit.
            await AccountActivation.ActivateAsync(users, triggers, user);

            logger.LogInformation("User {UserId} activated on first login.", user.Id);
        }
        else if (user is not null && user.Status != UserStatus.Active)
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            return "Error: Your account is not active. Please contact an administrator.";
        }

        return null;
    }

    /// <summary>
    /// Whether an external provider's sign-in skips this server's second factor for <paramref name="user"/>.
    /// </summary>
    /// <remarks>
    /// Only for an account a directory owns, whose provider decides how its people prove themselves. For a locally
    /// managed account, a linked provider is a second way in, not a second factor. A sign-in with no account skips it
    /// because there is nothing to ask about, and the page refuses it on its own terms.
    /// </remarks>
    public static bool ExternalSignInBypassesSecondFactor(ApplicationUser? user) => user is null || user.IsDirectorySourced;

    /// <summary>
    /// Sends a sign-in the framework is holding for a second factor to the step it owes: the code, or enrolment for
    /// an administrator who has no authenticator yet.
    /// </summary>
    /// <returns>Why it cannot continue, when the account has the requirement and no authenticator to ask.</returns>
    public static async Task<string?> ContinueToSecondFactorAsync(
        HttpContext context,
        UserManager<ApplicationUser> users,
        ApplicationUser user,
        IdentityRedirectManager redirect,
        IdentityServerConfig config,
        ILogger logger,
        string? returnUrl,
        bool rememberMe)
    {
        var next = new Dictionary<string, object?> { ["returnUrl"] = returnUrl, ["rememberMe"] = rememberMe };

        if (!await users.GetTwoFactorEnabledAsync(user))
        {
            // Asked for a second factor it does not have: the administrator rule (AdministratorSecondFactor).
            redirect.RedirectTo("account/second-factor/enrol", next);
            return null;
        }

        if (string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user)))
        {
            // Two-factor is on and there is no authenticator to ask — the flag was set some other way than
            // enrolment, which sets both. There is no code anybody could type, so the sign-in step would be a
            // page that can only fail; refusing here, and saying who can help, is the honest end.
            await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);

            logger.LogWarning("Sign-in refused for {UserId}: two-factor is on and no authenticator is enrolled.", user.Id);

            var administrator = config.Identity.DefaultAdmin.Email is { Length: > 0 } email
                ? $"an administrator, such as {email},"
                : "an administrator";

            return "Error: This account requires a second factor, but no authenticator is enrolled for it, so it "
                   + $"cannot sign in. Ask {administrator} to clear the requirement so you can enrol one.";
        }

        redirect.RedirectTo("account/second-factor", next);
        return null;
    }

    /// <summary>
    /// <paramref name="returnUrl"/> when it stays on this server, otherwise the account page.
    /// </summary>
    /// <remarks>
    /// For a link the page renders rather than a redirect it issues, which <see cref="Utils.IdentityRedirectManager"/>
    /// already confines. A protocol-relative <c>//host</c> is a well-formed relative URI and an absolute
    /// address in a browser, so it is refused by name — and so is <c>/\host</c>, which browsers read the same way.
    /// </remarks>
    public static string LocalOrHome(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl)
        && Uri.IsWellFormedUriString(returnUrl, UriKind.Relative)
        && returnUrl.StartsWith('/')
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
            ? returnUrl
            : "/";
}
