using System.Security.Claims;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Copies the access token's <c>permission</c> claims onto the signed-in principal.
/// </summary>
/// <remarks>
/// Identity sends permissions to the access token only, not to the identity token. The Portal's principal is built from
/// the identity token and userinfo, so it carries none of them. Without this, <c>PermissionView</c> hides every action,
/// and an administrator sees a read-only Portal with no error anywhere.
/// <para>
/// The token is parsed, not validated or introspected. It comes from the ticket this process stored after the token was
/// validated at sign-in, and introspection would be a network call on every request.
/// </para>
/// </remarks>
internal sealed class PermissionClaimsTransformation(IHttpContextAccessor accessor) : IClaimsTransformation
{
    // JsonWebTokenHandler, not the JwtSecurityTokenHandler this used to hold: that type is the legacy
    // handler, it is slower, and it rewrites claim types on the way out — the very behaviour the rest of this
    // pipeline turns off with MapInboundClaims = false.
    private static readonly JsonWebTokenHandler Handler = new();

    // GetTokenAsync re-enters AuthenticateAsync, which re-enters this. Without the guard the first request
    // after sign-in recurses until the stack gives out.
    private static readonly AsyncLocal<bool> InProgress = new();

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (InProgress.Value || principal.Identity?.IsAuthenticated is not true)
            return principal;

        // Already applied on this principal — transformation runs per authenticate, not per sign-in.
        if (principal.HasClaim(claim => claim.Type == LembosClaims.Permission))
            return principal;

        if (accessor.HttpContext is not { } context)
            return principal;

        InProgress.Value = true;
        try
        {
            var token = await context.GetTokenAsync("access_token");

            if (string.IsNullOrWhiteSpace(token) || !Handler.CanReadToken(token))
                return principal;

            var permissions = Handler.ReadJsonWebToken(token).Claims
                .Where(claim => claim.Type == LembosClaims.Permission)
                .ToList();

            if (permissions.Count is 0)
                return principal;

            // A clone rather than the original: the principal handed in may be cached by the authentication
            // stack, and mutating it would leak one request's claims into another's.
            var clone = principal.Clone();

            if (clone.Identity is ClaimsIdentity identity)
                identity.AddClaims(permissions);

            return clone;
        }
        catch (Exception)
        {
            // A malformed or missing token means no permissions, which hides actions. That is the safe
            // direction, and the API refuses the request regardless.
            return principal;
        }
        finally
        {
            InProgress.Value = false;
        }
    }
}
