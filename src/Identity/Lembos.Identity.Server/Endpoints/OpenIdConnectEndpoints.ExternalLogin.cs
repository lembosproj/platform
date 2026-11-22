using System.Security.Claims;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Client.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    private static async Task<IResult> LoginCallbackAsync(string provider, HttpContext context)
    {
        var result = await context.AuthenticateAsync(OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);

        // A provider that exposes no userinfo endpoint returns an unauthenticated identity carrying no user
        // claim. It cannot become an authentication cookie — antiforgery needs a name claim to bind CSRF
        // cookies to — so it is refused here rather than failing further in.
        if (result is not { Succeeded: true, Principal.Identity.IsAuthenticated: true })
        {
            throw new InvalidOperationException("The external authorization data cannot be used for authentication.");
        }

        var identity = new ClaimsIdentity(
            authenticationType: "ExternalLogin",
            nameType: ClaimTypes.Name,
            roleType: ClaimTypes.Role);

        var configured = ConfiguredProviderOf(result.Principal, context);
        var key = ProviderKeyOf(result.Principal, configured);

        // Identity here is configured with OpenIddict claim types, so GetExternalLoginInfoAsync() reads
        // Options.ClaimsIdentity.UserIdClaimType — "sub" — to find the provider key. An external cookie
        // without that claim cannot be matched back to a login.
        identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
            .SetClaim(ClaimTypes.Email, (configured is { Settings: { } emailFrom }
                ? FirstOf(result.Principal, emailFrom.ResolvedEmailClaims)
                : result.Principal.GetClaim(ClaimTypes.Email)) ?? NoReplyAddressOf(result.Principal, configured, key))
            .SetClaim(ClaimTypes.Name, configured is { Settings: { } nameFrom }
                ? FirstOf(result.Principal, nameFrom.ResolvedNameClaims)
                : result.Principal.GetClaim(ClaimTypes.Name))
            .SetClaim(ClaimTypes.NameIdentifier, key)
            .SetClaim(OpenIddictConstants.Claims.Subject, key)
            // Carried through because the login callback decides whether this external identity may attach
            // itself to an existing local account, and that decision turns on whether the provider verified
            // the address. Dropping the claim here would make every provider look unverified.
            .SetClaim(OpenIddictConstants.Claims.EmailVerified,
                result.Principal.GetClaim(OpenIddictConstants.Claims.EmailVerified));

        identity.SetClaim(OpenIddictConstants.Claims.Private.RegistrationId,
                result.Principal.GetClaim(OpenIddictConstants.Claims.Private.RegistrationId))
            .SetClaim(OpenIddictConstants.Claims.Private.ProviderName,
                result.Principal.GetClaim(OpenIddictConstants.Claims.Private.ProviderName));

        // Decided here, where the provider's own answer and the person's token are, and carried on as a verdict: the
        // groups behind it would not fit in the cookie that carries it.
        if (configured is { Name: var providerName }
            && await context.RequestServices.GetRequiredService<DirectoryMembership>().CheckAsync(
                providerName, result.Principal,
                result.Properties.GetTokenValue(OpenIddictClientAspNetCoreConstants.Tokens.BackchannelAccessToken),
                context.RequestAborted) is { } membership)
        {
            identity.SetClaim(Membership.AnswerClaim, membership.Answer.ToString())
                .SetClaim(Membership.ReasonClaim, membership.Reason);
        }

        var properties = new AuthenticationProperties(result.Properties.Items)
        {
            RedirectUri = result.Properties.RedirectUri ?? "/",

            // Nulled so the cookie's lifetime is the one configured on the handler rather than the remote
            // identity token's, which would otherwise sign people out on the provider's schedule.
            IssuedUtc = null,
            ExpiresUtc = null,

            IsPersistent = false
        };

        // Only the two tokens anything downstream reads: a cookie carrying the rest hits the 4KB per-domain
        // limit Safari enforces.
        properties.StoreTokens(result.Properties.GetTokens().Where(token => token.Name is
            OpenIddictClientAspNetCoreConstants.Tokens.BackchannelAccessToken or
            OpenIddictClientAspNetCoreConstants.Tokens.RefreshToken));

        await context.SignInAsync(new ClaimsPrincipal(identity), properties);
        return TypedResults.Redirect(properties.RedirectUri ?? "/");
    }

    /// <summary>The provider this sign-in came through, by name, with its settings where it has any.</summary>
    private static (string Name, ExternalProviderConfig? Settings)? ConfiguredProviderOf(
        ClaimsPrincipal principal,
        HttpContext context)
    {
        if (principal.GetClaim(OpenIddictConstants.Claims.Private.ProviderName) is not { } provider)
            return null;

        var options = context.RequestServices.GetRequiredService<IOptions<IdentityServerConfig>>().Value;
        return (provider, options.Identity.ExternalProviders.GetValueOrDefault(provider));
    }

    /// <summary>What the account's link to this provider is keyed by: the person's id there.</summary>
    /// <remarks>
    /// The provider's subject unless its type or configuration names another claim, such as Entra's <c>oid</c>
    /// (ADR010). A missing claim is refused rather than replaced by the subject: a link keyed by the wrong value
    /// matches nobody the directory provisioned.
    /// </remarks>
    private static string? ProviderKeyOf(ClaimsPrincipal principal, (string Name, ExternalProviderConfig? Settings)? provider)
    {
        var subject = principal.GetClaim(ClaimTypes.NameIdentifier);

        if (provider is not ({ } name, { IsOpenIdConnect: true } configured)
            || configured.ResolvedSubjectClaim == OpenIddictConstants.Claims.Subject)
        {
            return subject;
        }

        return principal.GetClaim(configured.ResolvedSubjectClaim)
               ?? throw new InvalidOperationException(
                   $"{name} sent no '{configured.ResolvedSubjectClaim}' claim to identify the person by. Ask for "
                   + "the scope that carries it, or name the claim it does send.");
    }

    /// <summary>
    /// The address GitHub and GitLab give somebody who publishes none, spelled as the directory's read spells it.
    /// </summary>
    /// <remarks>
    /// So a member who keeps their address private can still be provisioned at sign-in (ADR010), under the address the
    /// next read of the directory would give them anyway. It is never verified, so it links no existing account.
    /// </remarks>
    private static string? NoReplyAddressOf(
        ClaimsPrincipal principal,
        (string Name, ExternalProviderConfig? Settings)? provider,
        string? key) => key is null ? null : provider?.Settings switch
        {
            { Type: ExternalProviderType.GitHub } when principal.GetClaim("login") is { Length: > 0 } login =>
                $"{key}+{login}@users.noreply.github.com",
            { Type: ExternalProviderType.GitLab, ResolvedIssuer: { } instance }
                when principal.GetClaim(OpenIddictConstants.Claims.Nickname) is { Length: > 0 } username =>
                $"{key}-{username}@users.noreply.{instance.Host}",
            _ => null
        };

    /// <summary>
    /// The first of <paramref name="claims"/> the provider sent, by its own name or the one the client mapped it to.
    /// </summary>
    /// <remarks>
    /// The client also passes standard claims on under their framework names (<c>email</c> as
    /// <see cref="ClaimTypes.Email"/>), and a web provider such as GitHub's only under those, so both are asked.
    /// </remarks>
    internal static string? FirstOf(ClaimsPrincipal principal, IEnumerable<string> claims) =>
        claims.Select(claim => principal.GetClaim(claim) ?? principal.GetClaim(FrameworkNameOf(claim)))
            .FirstOrDefault(value => !string.IsNullOrEmpty(value));

    private static string FrameworkNameOf(string claim) => claim switch
    {
        OpenIddictConstants.Claims.Email => ClaimTypes.Email,
        OpenIddictConstants.Claims.Name => ClaimTypes.Name,
        _ => claim
    };
}
