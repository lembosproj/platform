using System.Security.Claims;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private static async Task<IResult> VerifyAsync(HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] PrincipalAuthority authority,
        [FromServices] IOpenIddictApplicationManager applicationManager,
        [FromServices] DelegationGrants delegationGrants)
    {
        var request = context.GetOpenIddictServerRequest();

        // If no user_code, redirect to the consent page to show the code entry form.
        if (request == null || string.IsNullOrEmpty(request.UserCode))
        {
            return Results.Redirect(context.Request.PathBase + "/connect/verify/consent");
        }

        // Handle consent form submissions posted from the consent page.
        if (HttpMethods.IsPost(context.Request.Method))
        {
            var form = await context.Request.ReadFormAsync();

            if (form.ContainsKey("submit.Deny"))
            {
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            if (form.ContainsKey("submit.Accept"))
            {
                return await AcceptVerifyConsentAsync(context, userManager, authority, delegationGrants);
            }
        }

        // Validate user code by authenticating with the OpenIddict server scheme.
        var authResult = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (!authResult.Succeeded)
        {
            var errorParams = new List<KeyValuePair<string, StringValues>>
            {
                new("error", OpenIddictConstants.Errors.InvalidToken),
                new("errorDescription", "The specified user code is not valid. Please make sure you typed it correctly.")
            };
            return Results.Redirect(
                context.Request.PathBase + "/connect/verify/consent" + QueryString.Create(errorParams));
        }

        // Code is valid — redirect to consent page with application details.
        var clientId = authResult.Principal?.GetClaim(OpenIddictConstants.Claims.ClientId);
        var applicationName = string.Empty;
        var scope = string.Empty;

        if (clientId != null)
        {
            var application = await applicationManager.FindByClientIdAsync(clientId);
            if (application != null)
            {
                applicationName = await applicationManager.GetLocalizedDisplayNameAsync(application) ?? string.Empty;
                if (authResult.Principal != null)
                {
                    scope = string.Join(" ", authResult.Principal.GetScopes());
                }
            }
        }

        var consentParams = new List<KeyValuePair<string, StringValues>>
        {
            new("user_code", request.UserCode), new("applicationName", applicationName), new("scope", scope)
        };
        return Results.Redirect(
            context.Request.PathBase + "/connect/verify/consent" + QueryString.Create(consentParams));
    }

    private static async Task<IResult> AcceptVerifyConsentAsync(
        HttpContext context,
        UserManager<ApplicationUser> userManager,
        PrincipalAuthority authority,
        [FromServices] DelegationGrants delegationGrants)
    {
        var user = await userManager.GetUserAsync(context.User) ??
                   throw new InvalidOperationException("The user details cannot be retrieved.");

        var authResult = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (!authResult.Succeeded)
        {
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidToken,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "The specified user code is not valid. Please make sure you typed it correctly."
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: OpenIddictConstants.Claims.Name,
            roleType: OpenIddictConstants.Claims.Role);

        identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
            .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
            .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user) ?? string.Empty)
            .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
            .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
            .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(user)]);

        var (permissions, isAdmin) = await GetPermissionClaimValuesAsync(authority, user);
        if (permissions.Count > 0)
            identity.SetClaims(LembosClaims.Permission, [.. permissions]);
        if (isAdmin)
            identity.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

        identity.SetScopes(authResult.Principal!.GetScopes());
        await ApplyDelegationGrantsAsync(identity, user, userManager, delegationGrants);
        identity.SetDestinations(claim => claim.GetDestItems());

        return Results.SignIn(new ClaimsPrincipal(identity),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
