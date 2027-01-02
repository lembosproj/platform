using System.Security.Claims;
using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Client;
using OpenIddict.Client.AspNetCore;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private static async Task<IResult> AuthorizeAsync(HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] PrincipalAuthority authority,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] IOpenIddictApplicationManager applicationManager,
        [FromServices] IOpenIddictAuthorizationManager authorizationManager,
        [FromServices] IOpenIddictScopeManager scopeManager,
        [FromServices] OpenIddictClientService clientService,
        [FromServices] BrowserSessions browserSessions,
        [FromServices] DelegationGrants delegationGrants,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] IOptions<IdentityServerConfig> configuration)
    {
        // Never serialize this object back to the user agent: for a PAR flow it holds the pushed
        // parameters, not just the ones the browser sent. Read Request.Query/Form when that is what is
        // wanted.
        var request = context.GetOpenIddictServerRequest() ??
                      throw new InvalidOperationException(
                          "The OpenID Connect request cannot be retrieved.");

        // Handle consent form submissions posted from the consent page.
        if (HttpMethods.IsPost(context.Request.Method))
        {
            var form = await context.Request.ReadFormAsync();

            // An answer another page sent is not the person's, and a yes may let an account act for them.
            if ((form.ContainsKey("submit.Deny") || form.ContainsKey("submit.Accept"))
                && await IdentityEndpoints.RefuseIfAntiforgeryFailsAsync(context, antiforgery) is { } forged)
            {
                return forged;
            }

            if (form.ContainsKey("submit.Deny"))
            {
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            if (form.ContainsKey("submit.Accept"))
            {
                return await AcceptAuthorizationConsentAsync(context, request,
                    userManager, authority, applicationManager, authorizationManager, scopeManager, delegationGrants,
                    configuration.Value);
            }
        }

        // Try to retrieve the user principal stored in the authentication cookie and redirect
        // the user agent to the login page (or to an external provider) in the following cases:
        //
        //  - If the user principal can't be extracted or the cookie is too old.
        //  - If prompt=login was specified by the client application.
        //  - If max_age=0 was specified by the client application (max_age=0 is equivalent to prompt=login).
        //  - If a max_age parameter was provided and the authentication cookie is not considered "fresh" enough.

        const string ignoreAuthenticationChallengeKey = "IgnoreAuthenticationChallenge";
        var result = await context.AuthenticateAsync();

        // A sign-in the person has since ended is no sign-in. Checked here, on every authorization and against the
        // database, rather than left to the cookie's checks, which may trust a session for half a minute and a
        // stamp for half an hour: signing a browser out ends its session and "sign out everywhere else" moves the
        // stamp (SignedInSessions) — and a browser still holding its cookie would otherwise come straight back for a
        // new code the moment its application asked.
        if (result is { Succeeded: true }
            && await SessionEndedAsync(result.Principal, signInManager, browserSessions))
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            result = AuthenticateResult.NoResult();
        }

        var reauthenticationRequested =
            request.HasPromptValue(OpenIddictConstants.PromptValues.Login) || request.MaxAge is 0 ||
            (request.MaxAge is not null && result.Properties?.IssuedUtc is not null &&
             TimeProvider.System.GetUtcNow() - result.Properties.IssuedUtc >
             TimeSpan.FromSeconds(request.MaxAge.Value));

        // The flag exists only to stop the one bounce through the login page from looping back into another
        // challenge. It is consumed here rather than merely read: left set, it would suppress every later
        // prompt=login and max_age for the life of the session, so a client asking the user to re-authenticate
        // before a sensitive action would silently get the original cookie back.
        var alreadyChallenged = context.Session.GetString(ignoreAuthenticationChallengeKey) is "true";
        if (alreadyChallenged)
        {
            context.Session.Remove(ignoreAuthenticationChallengeKey);
        }

        if (result is not { Succeeded: true } || (reauthenticationRequested && !alreadyChallenged))
        {
            // If the client application requested promptless authentication,
            // return an error indicating that the user is not logged in.
            if (request.HasPromptValue(OpenIddictConstants.PromptValues.None))
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.LoginRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The user is not logged in."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            // To avoid endless login endpoint -> authorization endpoint redirects, a special session entry is
            // used to skip the challenge if the user agent has already been redirected to the login endpoint.
            context.Session.SetString(ignoreAuthenticationChallengeKey, "true");

            // For applications that want to allow the client to select the external authentication provider
            // that will be used to authenticate the user, the identity_provider parameter can be used for that.
            if (!string.IsNullOrEmpty(request.IdentityProvider))
            {
                var registrations = await clientService.GetClientRegistrationsAsync();
                if (!registrations.Any(registration => string.Equals(registration.ProviderName,
                        request.IdentityProvider, StringComparison.Ordinal)))
                {
                    return Results.Forbid(
                        new AuthenticationProperties(new Dictionary<string, string?>
                        {
                            [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                                OpenIddictConstants.Errors.InvalidRequest,
                            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                                "The specified identity provider is not valid."
                        }),
                        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
                }

                var returnUrl = context.Request.PathBase + context.Request.Path + QueryString.Create(
                    context.Request.HasFormContentType ? context.Request.Form : context.Request.Query);
                var properties = signInManager.ConfigureExternalAuthenticationProperties(
                    provider: request.IdentityProvider,
                    redirectUrl: UriHelper.BuildRelative(context.Request.PathBase, "/account/external-login",
                        QueryString.Create([new KeyValuePair<string, string?>("returnUrl", returnUrl)])));

                properties.SetString(OpenIddictClientAspNetCoreConstants.Properties.ProviderName,
                    request.IdentityProvider);

                return Results.Challenge(properties, [OpenIddictClientAspNetCoreDefaults.AuthenticationScheme]);
            }

            return Results.Challenge(new AuthenticationProperties
            {
                RedirectUri = context.Request.PathBase + context.Request.Path + QueryString.Create(
                    context.Request.HasFormContentType ? context.Request.Form : context.Request.Query)
            });
        }

        var user = await userManager.GetUserAsync(result.Principal) ??
                   throw new InvalidOperationException("The user details cannot be retrieved.");

        if (await RefuseUnlessRoleHeldAsync(request, user, userManager, configuration.Value) is { } refused)
            return refused;

        var application = await applicationManager.FindByClientIdAsync(request.ClientId!) ??
                          throw new InvalidOperationException("Details concerning the calling client application cannot be found.");

        var authorizations = await authorizationManager.FindAsync(
            subject: await userManager.GetUserIdAsync(user),
            client: await applicationManager.GetIdAsync(application),
            status: OpenIddictConstants.Statuses.Valid,
            type: OpenIddictConstants.AuthorizationTypes.Permanent,
            scopes: request.GetScopes()).ToListAsync();

        switch (await applicationManager.GetConsentTypeAsync(application))
        {
            // If the consent is external (e.g. when authorizations are granted by a sysadmin),
            // immediately return an error if no authorization can be found in the database.
            case OpenIddictConstants.ConsentTypes.External when authorizations.Count is 0:
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.ConsentRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The logged in user is not allowed to access this client application."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

            // If the consent is implicit or if an authorization was found,
            // return an authorization response without displaying the consent form.
            case OpenIddictConstants.ConsentTypes.Implicit:
            case OpenIddictConstants.ConsentTypes.External when authorizations.Count is not 0:
            case OpenIddictConstants.ConsentTypes.Explicit when authorizations.Count is not 0 &&
                                                                !request.HasPromptValue(OpenIddictConstants.PromptValues
                                                                    .Consent):
                return await BuildAuthorizeSignInAsync(request, user,
                    userManager, authority, applicationManager, authorizationManager, scopeManager, authorizations,
                    ServiceAccountSignInManager.SessionId(result.Principal));

            // At this point, no authorization was found in the database and an error must be returned
            // if the client application specified prompt=none in the authorization request.
            case OpenIddictConstants.ConsentTypes.Explicit
                when request.HasPromptValue(OpenIddictConstants.PromptValues.None):
            case OpenIddictConstants.ConsentTypes.Systematic
                when request.HasPromptValue(OpenIddictConstants.PromptValues.None):
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.ConsentRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "Interactive user consent is required."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

            // In every other case, redirect to the consent page.
            default:
                var applicationName =
                    await applicationManager.GetLocalizedDisplayNameAsync(application) ?? string.Empty;
                var scopes = string.Join(" ", request.GetScopes());
                IEnumerable<KeyValuePair<string, StringValues>> queryParams = context.Request.HasFormContentType
                    ? context.Request.Form
                    : context.Request.Query;
                var consentParams = new List<KeyValuePair<string, StringValues>>(queryParams)
                {
                    new("applicationName", applicationName), new("requestedScopes", scopes)
                };
                return Results.Redirect(
                    context.Request.PathBase + "/connect/authorize/consent" + QueryString.Create(consentParams));
        }
    }

    private static async Task<IResult> AcceptAuthorizationConsentAsync(
        HttpContext context,
        OpenIddictRequest request,
        UserManager<ApplicationUser> userManager,
        PrincipalAuthority authority,
        IOpenIddictApplicationManager applicationManager,
        IOpenIddictAuthorizationManager authorizationManager,
        IOpenIddictScopeManager scopeManager,
        DelegationGrants delegationGrants,
        IdentityServerConfig configuration)
    {
        var user = await userManager.GetUserAsync(context.User) ??
                   throw new InvalidOperationException("The user details cannot be retrieved.");

        if (await RefuseUnlessRoleHeldAsync(request, user, userManager, configuration) is { } refused)
            return refused;

        var application = await applicationManager.FindByClientIdAsync(request.ClientId!) ??
                          throw new InvalidOperationException("Details concerning the calling client application cannot be found.");

        var authorizations = await authorizationManager.FindAsync(
            subject: await userManager.GetUserIdAsync(user),
            client: await applicationManager.GetIdAsync(application),
            status: OpenIddictConstants.Statuses.Valid,
            type: OpenIddictConstants.AuthorizationTypes.Permanent,
            scopes: request.GetScopes()).ToListAsync();

        // Ensure a malicious user can't abuse this POST-only path and
        // force it to return a valid response without the external authorization.
        if (authorizations.Count is 0 &&
            await applicationManager.HasConsentTypeAsync(application, OpenIddictConstants.ConsentTypes.External))
        {
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.ConsentRequired,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "The logged in user is not allowed to access this client application."
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        // The screen named the account that acts for the person, so accepting it authorises that account as well.
        if (configuration.OpenIdConnect.Applications.GetValueOrDefault(request.ClientId!)?.ActsThrough is { } agent)
            await delegationGrants.GrantAsync(await userManager.GetUserIdAsync(user), agent);

        return await BuildAuthorizeSignInAsync(request, user,
            userManager, authority, applicationManager, authorizationManager, scopeManager, authorizations,
            ServiceAccountSignInManager.SessionId(context.User));
    }

    /// <summary>
    /// Whether the browser's sign-in was ended after it was made: its browser session signed out, or the security
    /// stamp moved.
    /// </summary>
    private static async Task<bool> SessionEndedAsync(
        ClaimsPrincipal principal,
        SignInManager<ApplicationUser> signInManager,
        BrowserSessions browserSessions) =>
        await browserSessions.FindLiveAsync(ServiceAccountSignInManager.SessionId(principal)) is null
        || await signInManager.ValidateSecurityStampAsync(principal) is null;

    /// <summary>Refuses the authorization when the client requires a role the person does not hold.</summary>
    /// <remarks>
    /// Before a code exists, which is the last point anything decides: the client only authenticates (see
    /// <see cref="OpenIdConnectApplicationConfig.RequiredRole"/>). <c>access_denied</c> is the answer OAuth has
    /// for "this person, not this request", and it reaches the client as such rather than as a failed sign-in.
    /// </remarks>
    internal static async Task<IResult?> RefuseUnlessRoleHeldAsync(
        OpenIddictRequest request,
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        IdentityServerConfig configuration)
    {
        if (!configuration.OpenIdConnect.Applications.TryGetValue(request.ClientId ?? string.Empty, out var client)
            || client.Admits(await userManager.GetRolesAsync(user)))
        {
            return null;
        }

        return Results.Forbid(
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.AccessDenied,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                    $"Signing in to {client.DisplayName ?? request.ClientId} requires the {client.RequiredRole} role."
            }),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static async Task<IResult> BuildAuthorizeSignInAsync(
        OpenIddictRequest request,
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        PrincipalAuthority authority,
        IOpenIddictApplicationManager applicationManager,
        IOpenIddictAuthorizationManager authorizationManager,
        IOpenIddictScopeManager scopeManager,
        List<object> authorizations,
        string? browserSession)
    {
        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: OpenIddictConstants.Claims.Name,
            roleType: OpenIddictConstants.Claims.Role);

        // Same shape as the token endpoint builds: "name" is the display name and "preferred_username" the
        // sign-in name. They were swapped here, so the same user's "name" changed depending on which flow
        // minted the token, and a relying party rendering it showed an email address on one path and a
        // person's name on another.
        identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
            .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
            .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user))
            .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
            .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
            .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(user)]);

        var (permissions, isAdmin) = await GetPermissionClaimValuesAsync(authority, user);
        if (permissions.Count > 0)
            identity.SetClaims(LembosClaims.Permission, [.. permissions]);
        if (isAdmin)
            identity.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

        identity.SetScopes(request.GetScopes());
        identity.SetResources(await scopeManager.ListResourcesAsync(identity.GetScopes()).ToListAsync());

        // Automatically create a permanent authorization to avoid requiring explicit consent
        // for future authorization or token requests containing the same scopes.
        var authorization = authorizations.LastOrDefault();
        var application = await applicationManager.FindByClientIdAsync(request.ClientId!);
        authorization ??= await authorizationManager.CreateAsync(
            identity: identity,
            subject: await userManager.GetUserIdAsync(user),
            client: (await applicationManager.GetIdAsync(application!))!,
            type: OpenIddictConstants.AuthorizationTypes.Permanent,
            scopes: identity.GetScopes());

        // The permanent authorization stays the consent record — what the consent screen writes, and what a
        // person's grant to an agent is (DelegationGrants). The tokens, though, are issued under one of their own,
        // tagged with this browser's session: under the permanent one every browser's tokens shared a single row,
        // and signing one browser out had nothing to find them by (SignedInSessions).
        //
        // A program on the person's machine only borrows the browser to sign in, so its tokens carry no session and
        // outlive that browser's sign-out, as the device flow's do. "Everywhere else" still ends them.
        var issuedUnder = authorization;
        var isNative = await applicationManager.HasApplicationTypeAsync(
            application!, OpenIddictConstants.ApplicationTypes.Native);
        if (browserSession is not null || isNative)
        {
            var descriptor = new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = await applicationManager.GetIdAsync(application!),
                Subject = await userManager.GetUserIdAsync(user),
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.AdHoc,
                CreationDate = DateTimeOffset.UtcNow
            };
            if (browserSession is not null && !isNative)
            {
                descriptor.Properties[SignedInSessions.BrowserSessionProperty] =
                    JsonSerializer.SerializeToElement(browserSession);
            }

            descriptor.Scopes.UnionWith(identity.GetScopes());

            issuedUnder = await authorizationManager.CreateAsync(descriptor);
        }

        identity.SetAuthorizationId(await authorizationManager.GetIdAsync(issuedUnder));
        identity.SetDestinations(claim => claim.GetDestItems());

        return Results.SignIn(new ClaimsPrincipal(identity),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
