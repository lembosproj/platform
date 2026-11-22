using System.Security.Claims;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Identity;

public class IdentityClaimsTransformation(UserManager<ApplicationUser> userManager) : IClaimsTransformation
{
    private const string FrameworkScopeName = "framework";
    private const string FrameworkScopeValue = "lembos";

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        // The "sub" claim may contain a non-GUID value (e.g. an external provider's user ID).
        // UserManager.FindByIdAsync expects a GUID string, so skip transformation for non-GUID subjects.
        var userId = principal.FindFirstValue(OpenIddictConstants.Claims.Subject);
        if (string.IsNullOrEmpty(userId) || !Guid.TryParse(userId, out _))
        {
            return principal;
        }

        var user = await userManager.FindByIdAsync(userId);
        if (user == null)
        {
            return principal;
        }

        var clone = principal.Clone();
        if (clone.Identity is not ClaimsIdentity identity)
        {
            return clone;
        }

        identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
            .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
            .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user))
            .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
            .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user));

        return clone;
    }
}
