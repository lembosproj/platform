using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using static OpenIddict.Validation.OpenIddictValidationEvents;

namespace Lembos.ServiceDefaults.Api.Auth;

/// <summary>
/// Keeps an introspected token's principal for a short while, so a burst of requests carrying the same token
/// costs Identity one introspection rather than one each.
/// </summary>
/// <remarks>
/// Introspection is the right choice (ADR009): a revoked token stops working when the issuer says so, not when
/// it expires. Without a cache it costs one round trip to Identity per API request, and on Identity's side a walk
/// of the role tables per round trip. A Portal page that fires six queries would cause six introspections. The
/// cache bounds that cost and keeps introspection. An entry lives for
/// <see cref="ResourceServerConfig.IntrospectionCacheLifetime"/> or until the token's own expiry, whichever comes
/// first. So a revocation takes effect within that window, not at once.
/// <para>
/// Two handlers on OpenIddict's authentication pipeline. The first runs just before the introspection request
/// is sent. On a hit, it supplies the principal and withdraws the request. The second runs after the
/// introspected principal has passed OpenIddict's own checks on it, and records it. Entries are keyed by a hash
/// of the token, so the cache holds no token.
/// </para>
/// <para>
/// A cached principal is handed out as a copy. The principal the stack builds a request's <c>User</c> from is
/// mutable, and a claims transformation downstream would otherwise write into every later request's principal.
/// The copy is made identity by identity, not with <see cref="ClaimsPrincipal.Clone"/>, because that shares the
/// identities and so the claim lists.
/// </para>
/// </remarks>
public sealed class IntrospectionCache(IMemoryCache cache, ResourceServerConfig config)
{
    private sealed record Entry(ClaimsPrincipal Principal, OpenIddictResponse Response);

    /// <summary>Whether caching is on at all: a non-positive lifetime switches it off.</summary>
    public bool Enabled => config.IntrospectionCacheLifetime > TimeSpan.Zero;

    private static string KeyFor(string token) =>
        "introspection:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// A principal whose claims are its own. <c>ClaimsIdentity.Clone</c> copies the claims, and
    /// <c>ClaimsPrincipal.Clone</c> does not.
    /// </summary>
    private static ClaimsPrincipal Copy(ClaimsPrincipal principal) =>
        new(principal.Identities.Select(identity => identity.Clone()));

    /// <summary>The principal Identity vouched for recently, as a copy, or false when it has to be asked.</summary>
    public bool TryReuse(string token, out ClaimsPrincipal principal, out OpenIddictResponse response)
    {
        if (Enabled && cache.TryGetValue(KeyFor(token), out Entry? entry) && entry is not null)
        {
            principal = Copy(entry.Principal);
            response = entry.Response;
            return true;
        }

        principal = null!;
        response = null!;
        return false;
    }

    /// <summary>Keeps what Identity just vouched for, for the configured lifetime or until the token expires.</summary>
    public void Remember(string token, ClaimsPrincipal principal, OpenIddictResponse response)
    {
        if (!Enabled)
            return;

        // The token's own expiry caps the entry: a principal served from here past the token's lifetime
        // would be one the issuer no longer vouches for, and OpenIddict's lifetime check runs only on the
        // path that asked Identity.
        var until = config.IntrospectionCacheLifetime;

        if (principal.GetExpirationDate() is { } expiresAt)
        {
            var remaining = expiresAt - DateTimeOffset.UtcNow;

            if (remaining <= TimeSpan.Zero)
                return;

            until = remaining < until ? remaining : until;
        }

        cache.Set(
            KeyFor(token),
            new Entry(Copy(principal), response),
            new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = until, Size = 1 });
    }

    /// <summary>Supplies a recently introspected principal in place of asking Identity again.</summary>
    public sealed class ReuseIntrospectedPrincipal(IntrospectionCache cache) : IOpenIddictValidationHandler<ProcessAuthenticationContext>
    {
        public static OpenIddictValidationHandlerDescriptor Descriptor { get; }
            = OpenIddictValidationHandlerDescriptor.CreateBuilder<ProcessAuthenticationContext>()
                .UseSingletonHandler<ReuseIntrospectedPrincipal>()
                // Just ahead of the request being sent, and after the request has been prepared, so a miss
                // changes nothing about what OpenIddict goes on to do.
                .SetOrder(OpenIddictValidationHandlers.SendIntrospectionRequest.Descriptor.Order - 1)
                .SetType(OpenIddictValidationHandlerType.Custom)
                .Build();

        public ValueTask HandleAsync(ProcessAuthenticationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (!context.SendIntrospectionRequest || string.IsNullOrEmpty(context.AccessToken))
                return ValueTask.CompletedTask;

            if (!cache.TryReuse(context.AccessToken, out var principal, out var response))
                return ValueTask.CompletedTask;

            context.AccessTokenPrincipal = principal;
            context.IntrospectionResponse = response;

            // Withdrawn, not skipped: the handlers that send the request and check the answer are filtered on
            // this flag, and the answer they checked is the one being reused.
            context.SendIntrospectionRequest = false;

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Records a principal Identity has just vouched for, once OpenIddict's own checks on it have passed.
    /// </summary>
    public sealed class RememberIntrospectedPrincipal(IntrospectionCache cache) : IOpenIddictValidationHandler<ProcessAuthenticationContext>
    {
        public static OpenIddictValidationHandlerDescriptor Descriptor { get; }
            = OpenIddictValidationHandlerDescriptor.CreateBuilder<ProcessAuthenticationContext>()
                .UseSingletonHandler<RememberIntrospectedPrincipal>()
                // After the last check OpenIddict makes on an introspected principal, so what is remembered is
                // a principal that passed every one of them — a rejection records nothing.
                .SetOrder(OpenIddictValidationHandlers.ValidateIntrospectedTokenProofOfPossession.Descriptor.Order + 1)
                .SetType(OpenIddictValidationHandlerType.Custom)
                .Build();

        public ValueTask HandleAsync(ProcessAuthenticationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (!context.SendIntrospectionRequest
                || context.IsRejected
                || string.IsNullOrEmpty(context.AccessToken)
                || context.AccessTokenPrincipal is not { } principal
                || context.IntrospectionResponse is not { } response)
            {
                return ValueTask.CompletedTask;
            }

            cache.Remember(context.AccessToken, principal, response);

            return ValueTask.CompletedTask;
        }
    }
}
