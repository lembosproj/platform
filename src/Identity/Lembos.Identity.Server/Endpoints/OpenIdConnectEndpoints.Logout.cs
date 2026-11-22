using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private static async Task<IResult> LogoutAsync(HttpContext context,
        [FromServices] SignInManager<ApplicationUser> signInManager)
    {
        // Drop the local session first, then hand the response to OpenIddict.
        await signInManager.SignOutAsync();

        // Returning a SignOutResult on the OpenIddict scheme is what makes this RP-initiated logout rather
        // than a local one: OpenIddict checks post_logout_redirect_uri against the URIs the client actually
        // registered, honours id_token_hint, and echoes state back. Redirecting by hand — as this did — skips
        // every one of those checks, which turns the parameter into an open redirect and leaves the client
        // unable to correlate the response.
        //
        // With no post_logout_redirect_uri the RedirectUri below applies and the user lands on the login page.
        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/account/login" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }
}
