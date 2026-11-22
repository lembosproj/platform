using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private const string FrameworkScopeName = "framework";
    private const string FrameworkScopeValue = "lembos";

    /// <summary>
    /// Whether the subject is a person or a machine, so a resource server can tell without asking back.
    /// </summary>
    private const string PrincipalTypeClaimName = "principal_type";

    private const string PrincipalTypeService = "service";

    /// <summary>An OAuth error response, in the shape OpenIddict expects from the token endpoint.</summary>
    private static IResult Refuse(string error, string description) =>
        Results.Forbid(
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
            }),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    public static IEndpointConventionBuilder MapOpenIdConnectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var connectGroup = endpoints.MapGroup("/connect");

        connectGroup.MapMethods("/callback/login/{provider}", [HttpMethods.Get, HttpMethods.Post], LoginCallbackAsync);

        // Token endpoint. Its rate limit is applied globally by path, alongside the sign-in pages'.
        connectGroup.MapPost("/token", ExchangeTokenAsync);

        // End session endpoint. Both URIs are declared to OpenIddict (see SetEndSessionEndpointUris) so that
        // either one arrives here with the request already parsed and validated.
        connectGroup.MapMethods("/logout", [HttpMethods.Get, HttpMethods.Post], LogoutAsync);
        connectGroup.MapMethods("/endsession", [HttpMethods.Get, HttpMethods.Post], LogoutAsync);

        // Userinfo endpoint, authenticated on OpenIddict's *server* scheme rather than this host's default.
        //
        // The default here is the Identity application cookie, which is right for the sign-in pages and wrong
        // for every endpoint a client calls with a token: without naming a scheme, the bearer token in the
        // Authorization header is never validated, context.User is the anonymous cookie principal, and the
        // userinfo handler cannot find the account the token was issued for. It answers 401 invalid_token — a
        // reply that reads as a bad or expired token rather than as an endpoint that never looked at it.
        //
        // The server scheme rather than the validation one used by the admin surface, because this endpoint
        // belongs to the authorization server itself: EnableUserInfoEndpointPassthrough hands the request
        // here with the token already validated by the server component that issued it.
        connectGroup.MapGet("/userinfo", GetUserinfoAsync)
            .RequireAuthorization(new AuthorizationPolicyBuilder(
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .Build());

        // Authorization endpoint (consent-based authorization flow)
        connectGroup.MapMethods("/authorize", [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync);

        // Verification endpoint (device code flow)
        connectGroup.MapMethods("/verify", [HttpMethods.Get, HttpMethods.Post], VerifyAsync);

        return connectGroup;
    }

    /// <summary>
    /// What a token issued to <paramref name="user"/> may carry: the permissions their roles confer, sorted.
    /// </summary>
    private static async Task<(List<string> Permissions, bool IsAdmin)> GetPermissionClaimValuesAsync(
        PrincipalAuthority authority,
        ApplicationUser user)
    {
        var (permissions, isAdmin) = await authority.ResolveAsync(user);

        return ([.. permissions.Order()], isAdmin);
    }
}
