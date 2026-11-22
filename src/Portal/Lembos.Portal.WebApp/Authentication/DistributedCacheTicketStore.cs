using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Keeps the signed-in session server-side, leaving the cookie holding only a key.
/// </summary>
/// <remarks>
/// The Portal sets <c>SaveTokens</c>, and the access token carries one <c>permission</c> claim per permission (ADR006).
/// So an administrator's ticket is several kilobytes. In a cookie it is sent on every request, including each static
/// asset, and Kestrel answers <c>431 Request Header Fields Too Large</c> once it passes the header limit. Sign-in then
/// seems to work, but the page renders without its CSS and JavaScript. A higher limit only moves the threshold, because
/// the ticket grows with the number of permissions.
/// <para>
/// Redis rather than memory, because the cookie outlives the process that issued it, and two replicas would each hold
/// half the sessions.
/// </para>
/// </remarks>
internal sealed class DistributedCacheTicketStore : ITicketStore
{
    private const string KeyPrefix = "portal:auth:";

    private readonly IDistributedCache _cache;
    private readonly IDataProtector _protector;

    /// <remarks>
    /// <c>TicketSerializer</c> writes plaintext, and the ticket carries the access, identity and refresh tokens. So the
    /// entry is protected before it is written, as the token store's entries are.
    /// </remarks>
    public DistributedCacheTicketStore(IDistributedCache cache, IDataProtectionProvider protection)
    {
        _cache = cache;
        _protector = protection.CreateProtector("Lembos.Portal.Tickets.v1");
    }

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        // An opaque key per sign-in: the session's own id, itself a fresh random value, so nothing about the person
        // is derivable from it and it is the only thing the cookie ends up carrying. The session's id rather than
        // a second one, so that a session ended where only its id is known — Identity refusing its refresh — can
        // take its ticket with it (KeyFor), and the cookie stops being a sign-in the next request believes.
        var key = KeyFor(ticket.Principal.FindFirst(PortalClaims.SessionId)?.Value ?? Guid.NewGuid().ToString("N"));
        await RenewAsync(key, ticket);
        return key;
    }

    /// <summary>The key a session's ticket is stored under.</summary>
    public static string KeyFor(string sessionId) => $"{KeyPrefix}{sessionId}";

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        var options = new DistributedCacheEntryOptions();

        // Expire the entry with the ticket rather than on a fixed window, so the server-side copy cannot
        // outlive the cookie that references it — an entry that survives its cookie is an authenticated
        // session nobody can sign out of.
        if (ticket.Properties.ExpiresUtc is { } expires)
            options.SetAbsoluteExpiration(expires);
        else
            options.SetSlidingExpiration(TimeSpan.FromHours(8));

        return _cache.SetAsync(key, _protector.Protect(TicketSerializer.Default.Serialize(ticket)), options);
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        var bytes = await _cache.GetAsync(key);

        // A miss is an expired or evicted session, not an error: returning null signs the caller out and
        // sends them back through sign-in, which is the correct recovery.
        if (bytes is null)
            return null;

        AuthenticationTicket? ticket;
        try
        {
            ticket = TicketSerializer.Default.Deserialize(_protector.Unprotect(bytes));
        }
        catch (CryptographicException)
        {
            // An entry written before protection was added, or under a key that has since been revoked.
            // Indistinguishable from a miss as far as the caller is concerned, and handled the same way.
            return null;
        }

        // A ticket stored under any key but its session's own is one nothing can end: the session's end knows only
        // the id, so it removed a key this ticket was never under, the cookie went on being believed, and every page
        // it loaded rendered signed in with no token behind it. Sign-ins from before the keys were the session's
        // looked exactly like that, so they are sent back through sign-in once rather than kept.
        return ticket?.Principal.FindFirst(PortalClaims.SessionId)?.Value is { } sessionId && key == KeyFor(sessionId)
            ? ticket
            : null;
    }

    public Task RemoveAsync(string key) => _cache.RemoveAsync(key);
}
