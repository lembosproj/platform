using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>The tokens held for one signed-in session.</summary>
/// <param name="ExpiresAt">
/// When the access token stops being accepted. An absolute time, because the <c>expires_in</c> seconds that the
/// endpoint returns mean nothing minutes or hours later.
/// </param>
public sealed record TokenSet(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// Whether the access token should be replaced before use.
    /// </summary>
    /// <remarks>
    /// Thirty seconds early, so a token does not expire between this check and the Orchestrator validating it, and to
    /// allow for small clock differences between the two hosts.
    /// </remarks>
    public bool NeedsRefresh(TimeProvider time) =>
        time.GetUtcNow() >= ExpiresAt.AddSeconds(-30);
}

/// <summary>
/// Where a session's tokens live: server-side, keyed by an opaque session id.
/// </summary>
/// <remarks>
/// Not in a claim on the principal: a claim cannot be updated, and refreshing means replacing the tokens. Redis rather
/// than memory, for the same reason the ticket store uses it.
/// </remarks>
public sealed class PortalTokenStore
{
    private const string KeyPrefix = "portal:tokens:";

    /// <summary>Matches the cookie's lifetime, so tokens and session expire together.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    private readonly IDistributedCache _cache;
    private readonly IDataProtector _protector;

    /// <remarks>
    /// Encrypted, because these are the person's live access and refresh tokens: anyone who can read the cache could
    /// otherwise act as any signed-in person. The purpose string keeps a payload from this store from being replayed
    /// into the ticket store, and the other way round. They share a key ring but not a context.
    /// </remarks>
    public PortalTokenStore(IDistributedCache cache, IDataProtectionProvider protection)
    {
        _cache = cache;
        _protector = protection.CreateProtector("Lembos.Portal.Tokens.v1");
    }

    public async Task<TokenSet?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var payload = await _cache.GetStringAsync(KeyPrefix + sessionId, cancellationToken);

        if (payload is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<TokenSet>(_protector.Unprotect(payload));
        }
        catch (CryptographicException)
        {
            // Written under a key this process cannot read — an entry from before protection was added, or
            // one whose key has been revoked. Treated as absent, which sends the session back through
            // sign-in rather than failing the request it was in the middle of.
            return null;
        }
    }

    public Task SetAsync(string sessionId, TokenSet tokens, CancellationToken cancellationToken = default) =>
        _cache.SetStringAsync(
            KeyPrefix + sessionId,
            _protector.Protect(JsonSerializer.Serialize(tokens)),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime },
            cancellationToken);

    public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default) =>
        _cache.RemoveAsync(KeyPrefix + sessionId, cancellationToken);
}
