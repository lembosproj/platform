using System.Security.Claims;
using Lembos.Core.Authorization;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Identity;

public static class ClaimExtensions
{
    extension(Claim claim)
    {
        public IEnumerable<string> GetDestItems()
        {
            // Note: by default, claims are NOT automatically included in the access and identity tokens.
            // To allow OpenIddict to serialize them, you must attach them a destination, that specifies
            // whether they should be included in access tokens, in identity tokens or in both.

            switch (claim.Type)
            {
                case OpenIddictConstants.Claims.Name or OpenIddictConstants.Claims.PreferredUsername:
                    yield return OpenIddictConstants.Destinations.AccessToken;

                    if (claim.Subject!.HasScope(OpenIddictConstants.Scopes.Profile))
                        yield return OpenIddictConstants.Destinations.IdentityToken;

                    yield break;

                // Scopes.X, not Permissions.Scopes.X. The latter are the "scp:"-prefixed constants used to
                // register what a client is *allowed* to ask for; a granted scope is the bare name. Checking
                // a granted scope against "scp:profile" is always false, which silently stripped the name,
                // email and role claims from every identity token and every userinfo response — leaving the
                // Portal with a principal carrying nothing but "sub", and a profile card showing a raw id.
                case OpenIddictConstants.Claims.Email:
                    yield return OpenIddictConstants.Destinations.AccessToken;

                    if (claim.Subject!.HasScope(OpenIddictConstants.Scopes.Email))
                        yield return OpenIddictConstants.Destinations.IdentityToken;

                    yield break;

                case OpenIddictConstants.Claims.Role:
                    yield return OpenIddictConstants.Destinations.AccessToken;

                    if (claim.Subject!.HasScope(OpenIddictConstants.Scopes.Roles))
                        yield return OpenIddictConstants.Destinations.IdentityToken;

                    yield break;

                // Permission and admin claims go to the access token only — they are what the API
                // authorizes on, and neither belongs in an identity token handed to a browser. Named
                // explicitly rather than left to the default branch, so that a claim the API depends on
                // cannot lose its destination to an edit of the fallback.
                case LembosClaims.Permission or LembosClaims.Admin:
                    yield return OpenIddictConstants.Destinations.AccessToken;
                    yield break;

                // Never include the security stamp in the access and identity tokens, as it's a secret value.
                case "AspNet.Identity.SecurityStamp": yield break;

                default:
                    yield return OpenIddictConstants.Destinations.AccessToken;
                    yield break;
            }
        }
    }
}
