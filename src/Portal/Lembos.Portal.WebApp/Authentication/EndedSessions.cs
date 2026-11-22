using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Endpoints;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Sends a page load from a session that Identity no longer extends back through sign-in, before the page renders.
/// </summary>
/// <remarks>
/// Without it the cookie is still believed for that request, and the person sees the whole Portal signed in with every
/// list refused. Signing out everywhere from Identity's account page is the usual way to get here. An open page's
/// reload (PortalSession) is the usual way to load such a page.
/// <para>
/// Pages only, not every request: asking the token store is a round trip, and static assets do not need the answer.
/// Asking for the token on a page load also refreshes it before the page's own calls.
/// </para>
/// </remarks>
internal static class EndedSessions
{
    public static IApplicationBuilder ChallengeEndedSessions(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>() is null
                || context.User.FindFirst(PortalClaims.SessionId)?.Value is not { Length: > 0 } sessionId
                || await context.RequestServices.GetRequiredService<PortalAccessTokenProvider>()
                    .GetAccessTokenAsync(sessionId, context.RequestAborted) is not null)
            {
                await next(context);
                return;
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.ChallengeAsync(
                OpenIdConnectDefaults.AuthenticationScheme,
                new AuthenticationProperties
                {
                    RedirectUri = $"{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}"
                });
        });
}
