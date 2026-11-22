using System.Security.Claims;
using Lembos.Identity.Server.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Whether an external provider has <em>proven</em> the address it asserts.</summary>
/// <remarks>
/// Asked every time an external identity is linked to an existing account by its address. Without the proof, whoever
/// can register that address at a permissive provider would take over the local account that uses it.
/// </remarks>
internal sealed class ExternalEmailVerificationService(
    IOptions<IdentityServerConfig> options,
    ILogger<ExternalEmailVerificationService> logger)
{
    /// <summary>Whether the provider's email address has been proven rather than merely asserted.</summary>
    /// <remarks>
    /// True when the provider sends <c>email_verified=true</c>, or when the operator has marked the provider as
    /// trusted. An absent claim counts as unverified, because the provider may let the user type any address.
    /// </remarks>
    public bool HasVerifiedEmail(ExternalLoginInfo loginInfo)
    {
        var claim = loginInfo.Principal.FindFirstValue(OpenIddictConstants.Claims.EmailVerified);
        if (bool.TryParse(claim, out var verified))
        {
            return verified;
        }

        var providerOptions = options.Value.Identity.ExternalProviders.GetValueOrDefault(loginInfo.LoginProvider);
        if (providerOptions?.TrustsEmailVerification is true)
        {
            return true;
        }

        logger.LogInformation(
            "Provider {Provider} asserted no verified email. Treating the address as unverified.",
            loginInfo.LoginProvider);
        return false;
    }
}
