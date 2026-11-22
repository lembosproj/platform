using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private static async Task<IResult> GetUserinfoAsync(HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager)
    {
        // Resolved by the token's "sub", the way every other token-authenticated path here does
        // (see the consent and delegation handlers). UserManager.GetUserAsync looks for
        // ClaimTypes.NameIdentifier, which is what the *cookie* principal carries — a token principal carries
        // "sub" and nothing else, so that call returned null for every caller holding a valid access token
        // and this endpoint answered 401 invalid_token to all of them.
        var subject = context.User.GetClaim(OpenIddictConstants.Claims.Subject);

        var user = string.IsNullOrEmpty(subject) ? null : await userManager.FindByIdAsync(subject);

        if (user is null)
        {
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme],
                properties: new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidToken,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "The specified access token is bound to an account that no longer exists."
                }));
        }

        var claims = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            // Note: the "sub" claim is a mandatory claim and must be included in the JSON response.
            [OpenIddictConstants.Claims.Subject] = await userManager.GetUserIdAsync(user)
        };

        // A client that asked for and was granted "profile" expects the profile claims here (OIDC Core 5.4).
        // Omitting them forces clients to read the identity token for a display name, which defeats the point
        // of the endpoint for anything holding only an access token.
        if (context.User.HasScope(OpenIddictConstants.Scopes.Profile))
        {
            claims[OpenIddictConstants.Claims.Name] = user.DisplayName;
            claims[OpenIddictConstants.Claims.PreferredUsername] = await userManager.GetUserNameAsync(user);
        }

        if (context.User.HasScope(OpenIddictConstants.Scopes.Email))
        {
            claims[OpenIddictConstants.Claims.Email] = await userManager.GetEmailAsync(user);
            claims[OpenIddictConstants.Claims.EmailVerified] = await userManager.IsEmailConfirmedAsync(user);
        }

        if (context.User.HasScope(OpenIddictConstants.Scopes.Roles))
        {
            claims[OpenIddictConstants.Claims.Role] = await userManager.GetRolesAsync(user);
        }

        return Results.Ok(claims);
    }
}
