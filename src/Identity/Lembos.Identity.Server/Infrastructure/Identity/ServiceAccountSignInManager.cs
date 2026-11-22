using System.Security.Claims;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Refuses to sign in a machine, or an account that has been archived.</summary>
/// <remarks>
/// A service account is an account like any other, so it inherits every sign-in path a person has, and none of them
/// may open for it. <see cref="CanSignInAsync"/> closes them in one place, because <c>PreSignInCheck</c> calls it on
/// every entry point, including the checks the token endpoint makes before it issues against an authorization code or a
/// subject token. Password reset never uses a <see cref="SignInManager{TUser}"/>, so it is blocked where it lives.
/// Service accounts are also created with no password, email or confirmation, so the framework's own
/// <c>RequireConfirmedAccount</c> check refuses them on a path added later.
/// <para>
/// The same hook refuses an archived account, so a grant that resumes a session, such as a refresh, stops working too.
/// <see cref="IsTwoFactorEnabledAsync"/> carries the administrator rule (<see cref="AdministratorSecondFactor"/>),
/// because every password sign-in asks it.
/// </para>
/// </remarks>
internal sealed class ServiceAccountSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation,
    AdministratorSecondFactor administrators)
    : SignInManager<ApplicationUser>(
        userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(ApplicationUser user)
    {
        if (user.Type is AccountType.Service)
        {
            // Logged as a warning, not information: a machine reaching a sign-in path means either a
            // misconfigured integration or someone trying the account's address against the login form, and
            // both are worth seeing.
            Logger.LogWarning(
                "Refused sign-in for service account {AccountId}: machines authenticate as an OAuth client, "
                + "never through a sign-in path.", user.Id);

            return false;
        }

        // An archived account, refused here rather than at each entry point.
        //
        // This is what makes deprovisioning take effect. Every grant that resumes an existing session runs
        // through this check — the refresh token above all, which the token endpoint calls this method to
        // authorise and which otherwise keeps minting access tokens for a leaver for the fourteen days a
        // refresh token lives. The password grant and the login form each carried their own copy of this
        // rule, so archiving stopped a *new* sign-in and did nothing about a session already open.
        //
        // Disabled specifically, not "anything other than Active". Invited is the status a person holds
        // until their first successful sign-in promotes them, and that promotion happens *after*
        // PreSignInCheck has called this — so refusing every non-Active status here would refuse the one
        // sign-in that invite acceptance depends on, and no one invited could ever activate.
        if (user.Status is UserStatus.Disabled)
        {
            Logger.LogWarning(
                "Refused sign-in for archived account {AccountId}: the account is disabled.", user.Id);

            return false;
        }

        return await base.CanSignInAsync(user);
    }

    /// <summary>
    /// Reports a second factor for an administrator who has none yet, so their password is held for one.
    /// </summary>
    /// <remarks>
    /// When this is true, the framework answers <see cref="SignInResult.TwoFactorRequired"/> and keeps the account in
    /// its two-factor cookie instead of issuing a session, so the person is not signed in until enrolled. A passkey
    /// sign-in, and a provider's sign-in to an account a directory owns, skip the second factor (see
    /// <c>SignInCompletion.ExternalSignInBypassesSecondFactor</c>).
    /// </remarks>
    public override async Task<bool> IsTwoFactorEnabledAsync(ApplicationUser user) =>
        await base.IsTwoFactorEnabledAsync(user) || await administrators.MustEnrolAsync(UserManager, user);

    // ── The browser session ──

    /// <summary>
    /// OpenID Connect's <c>sid</c>: the claim naming the browser session behind this server's cookie.
    /// </summary>
    public const string SessionIdClaim = "sid";

    /// <summary>
    /// The browser session of <paramref name="principal"/>; null for a cookie from before sessions were recorded.
    /// </summary>
    public static string? SessionId(ClaimsPrincipal? principal) => principal?.FindFirstValue(SessionIdClaim);

    /// <summary>Set during a passkey sign-in, which the framework completes as if it were a password's.</summary>
    private bool _signingInWithPasskey;

    /// <summary>Starts a browser session for every new sign-in, unless the caller carries one over.</summary>
    /// <remarks>
    /// Every sign-in path ends here, so a session is recorded however the person arrived, also on a path added later.
    /// The store comes from the request's services because this request's database context must write the row. A
    /// manager built outside a request, as in the tests of its guards, signs nobody in.
    /// </remarks>
    public override async Task SignInWithClaimsAsync(
        ApplicationUser user,
        AuthenticationProperties? authenticationProperties,
        IEnumerable<Claim> additionalClaims)
    {
        var claims = additionalClaims.ToList();

        if (!claims.Any(claim => claim.Type == SessionIdClaim))
        {
            var sessions = Context.RequestServices.GetRequiredService<BrowserSessions>();
            var id = await sessions.StartAsync(user.Id, MethodOf(claims), Context.Request.Headers.UserAgent.ToString(),
                Context.Connection.RemoteIpAddress?.ToString());

            claims.Add(new Claim(SessionIdClaim, id));
        }

        await base.SignInWithClaimsAsync(user, authenticationProperties, claims);
    }

    /// <summary>A passkey sign-in, marked so its session says "Passkey" rather than the framework's "pwd".</summary>
    public override async Task<SignInResult> PasskeySignInAsync(string credentialJson)
    {
        _signingInWithPasskey = true;
        try
        {
            return await base.PasskeySignInAsync(credentialJson);
        }
        finally
        {
            _signingInWithPasskey = false;
        }
    }

    /// <summary>
    /// Ends this browser's sign-in, its cookie and everything it opened: every application it signed in to loses its
    /// tokens (SignedInSessions).
    /// </summary>
    /// <remarks>Every way out arrives here, also an application's end-session request (ADR006).</remarks>
    public override async Task SignOutAsync()
    {
        if (SessionId(Context.User) is { } id && await UserManager.GetUserAsync(Context.User) is { } user)
            await Context.RequestServices.GetRequiredService<SignedInSessions>().SignOutBrowserAsync(user, id);

        await base.SignOutAsync();
    }

    /// <summary>How the person proved who they are, from the claims the framework signs them in with.</summary>
    private string MethodOf(IReadOnlyList<Claim> claims)
    {
        var provider = claims.FirstOrDefault(claim => claim.Type == ClaimTypes.AuthenticationMethod)?.Value;
        var amr = claims.FirstOrDefault(claim => claim.Type == "amr")?.Value;

        return (amr, provider) switch
        {
            ("mfa", { } name) => $"{name} and code",
            ("mfa", null) => "Password and code",
            (_, { } name) => name,
            _ when _signingInWithPasskey => "Passkey",
            _ => "Password"
        };
    }

    /// <summary>Re-issues the session after an account change, keeping its browser session.</summary>
    /// <remarks>
    /// The framework's version keeps only the authentication method and <c>amr</c>, so a refresh would start a second
    /// browser session for the same browser.
    /// </remarks>
    public override async Task RefreshSignInAsync(ApplicationUser user)
    {
        var current = await Context.AuthenticateAsync(IdentityConstants.ApplicationScheme);

        var carried = new[] { ClaimTypes.AuthenticationMethod, "amr", SessionIdClaim }
            .Select(type => current.Principal?.FindFirst(type))
            .OfType<Claim>()
            .ToList();

        await SignInWithClaimsAsync(user, current.Properties, carried);
    }

    /// <summary>
    /// The claims a session keeps when the cookie middleware re-checks it against the security stamp, which
    /// rebuilds the principal from the account and would otherwise drop them.
    /// </summary>
    public static Task KeepSessionClaims(SecurityStampRefreshingPrincipalContext context)
    {
        if (context.NewPrincipal?.Identity is ClaimsIdentity identity)
        {
            foreach (var type in new[] { ClaimTypes.AuthenticationMethod, "amr", SessionIdClaim })
            {
                if (context.CurrentPrincipal?.FindFirst(type) is { } claim && !identity.HasClaim(c => c.Type == type))
                    identity.AddClaim(new Claim(claim.Type, claim.Value));
            }
        }

        return Task.CompletedTask;
    }
}
