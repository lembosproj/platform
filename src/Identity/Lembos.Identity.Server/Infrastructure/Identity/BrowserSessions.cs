using System.Security.Cryptography;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// The browser sessions behind this server's cookie: started at sign-in, checked whenever the cookie is presented,
/// ended by signing out.
/// </summary>
/// <remarks>
/// Live means not ended and seen within the cookie's own fortnight: a row nobody has presented for longer belongs to
/// a cookie that has expired, and listing it would show a browser that is no longer signed in.
/// <para>
/// Filtered in memory rather than in SQL. A person has a handful of rows, and the times are
/// <see cref="DateTimeOffset"/>, which the test suite's SQLite cannot compare in a query.
/// </para>
/// </remarks>
internal sealed class BrowserSessions(ApplicationDbContext db, IMemoryCache cache)
{
    /// <summary>How long a session lasts unseen: the application cookie's own sliding fortnight.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromDays(14);

    /// <summary>How stale <see cref="BrowserSession.LastSeenAt"/> may be before a request writes it again.</summary>
    /// <remarks>
    /// Static files present the cookie too, so a write on every request would mean a write per asset.
    /// </remarks>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    /// <summary>How long the cookie check may trust a session it found live before asking the database again.</summary>
    /// <remarks>
    /// The authorization endpoint does not use it: it asks <see cref="FindLiveAsync"/> every time. So a browser signed
    /// out from the account page gets no new code at once, and loses this server's own pages within this time.
    /// </remarks>
    private static readonly TimeSpan CheckCache = TimeSpan.FromSeconds(30);

    public static bool IsLive(BrowserSession session, DateTimeOffset now) =>
        session.EndedAt is null && now - session.LastSeenAt < IdleLimit;

    /// <summary>Records a new sign-in and returns its id, clearing the person's sessions that have lapsed.</summary>
    public async Task<string> StartAsync(Guid userId, string? method, string? userAgent, string? address)
    {
        var now = DateTimeOffset.UtcNow;

        // Pruned here, at the person's next sign-in, rather than by a job: the rows are theirs, few, and nothing
        // else reads them.
        var lapsed = (await db.BrowserSessions.Where(session => session.UserId == userId).ToListAsync())
            .Where(session => !IsLive(session, now));
        db.BrowserSessions.RemoveRange(lapsed);

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        db.BrowserSessions.Add(new BrowserSession
        {
            Id = id,
            UserId = userId,
            SignedInAt = now,
            LastSeenAt = now,
            Method = method,
            UserAgent = Truncate(userAgent, 512),
            Address = Truncate(address, 64)
        });

        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>The session <paramref name="id"/> names, if it is still live.</summary>
    public async Task<BrowserSession?> FindLiveAsync(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;

        var session = await db.BrowserSessions.FindAsync(id);
        return session is not null && IsLive(session, DateTimeOffset.UtcNow) ? session : null;
    }

    /// <summary>
    /// Whether the cookie naming <paramref name="id"/> may still be honoured, noting that it was seen.
    /// </summary>
    public async Task<bool> AcceptAsync(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return false;

        if (cache.TryGetValue(CacheKey(id), out _))
            return true;

        if (await FindLiveAsync(id) is not { } session)
            return false;

        var now = DateTimeOffset.UtcNow;
        if (now - session.LastSeenAt > TouchInterval)
        {
            session.LastSeenAt = now;
            await db.SaveChangesAsync();
        }

        cache.Set(CacheKey(id), true, CheckCache);
        return true;
    }

    /// <summary>The person's live sessions, most recently seen first.</summary>
    public async Task<IReadOnlyList<BrowserSession>> LiveForAsync(Guid userId)
    {
        var now = DateTimeOffset.UtcNow;
        return [.. (await db.BrowserSessions.Where(session => session.UserId == userId).ToListAsync())
            .Where(session => IsLive(session, now))
            .OrderByDescending(session => session.LastSeenAt)];
    }

    /// <summary>Ends one of the person's sessions. Another person's id is not theirs to end, and is ignored.</summary>
    public async Task<bool> EndAsync(Guid userId, string id)
    {
        var session = await db.BrowserSessions.FindAsync(id);
        if (session is null || session.UserId != userId || session.EndedAt is not null)
            return false;

        session.EndedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        cache.Remove(CacheKey(id));
        return true;
    }

    /// <summary>Ends every one of the person's live sessions but <paramref name="except"/>.</summary>
    public async Task EndAllAsync(Guid userId, string? except)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var session in await LiveForAsync(userId))
        {
            if (session.Id == except)
                continue;

            session.EndedAt = now;
            cache.Remove(CacheKey(session.Id));
        }

        await db.SaveChangesAsync();
    }

    private static string CacheKey(string id) => $"browser-session:{id}";

    private static string? Truncate(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];
}

/// <summary>A browser and its system as a person names them (Chrome, macOS), from what it says it is.</summary>
/// <remarks>
/// Every Chromium browser also calls itself Chrome and Safari, so Edge, Opera and Vivaldi are matched first, and Chrome
/// before Safari. Good enough for "is this mine?"; it is not a fingerprint, and nothing trusts it.
/// </remarks>
internal static class BrowserDescription
{
    /// <summary>The browser — "Chrome" — or what to call one that does not say.</summary>
    public static string BrowserOf(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) ? "Unknown browser" : Family(userAgent) ?? "A browser";

    /// <summary>The system it runs on — "macOS", "iPhone" — or null when it does not say.</summary>
    /// <remarks>iPhone and iPad before macOS: both also say "Mac OS X".</remarks>
    public static string? SystemOf(string? userAgent) => userAgent switch
    {
        null => null,
        _ when userAgent.Contains("iPhone", StringComparison.Ordinal) => "iPhone",
        _ when userAgent.Contains("iPad", StringComparison.Ordinal) => "iPad",
        _ when userAgent.Contains("Android", StringComparison.Ordinal) => "Android",
        _ when userAgent.Contains("Mac OS X", StringComparison.Ordinal) => "macOS",
        _ when userAgent.Contains("Windows", StringComparison.Ordinal) => "Windows",
        _ when userAgent.Contains("Linux", StringComparison.Ordinal) => "Linux",
        _ => null
    };

    /// <summary>The browser's logo under wwwroot/icons/devicons, or null for one without a logo there.</summary>
    /// <remarks>No Brave: it sends Chrome's user agent on purpose, so it is listed as Chrome.</remarks>
    public static string? IconOf(string? userAgent) => Family(userAgent) switch
    {
        "Edge" => "icons/devicons/edge.svg",
        "Opera" => "icons/devicons/opera.svg",
        "Vivaldi" => "icons/devicons/vivaldi.svg",
        "Firefox" => "icons/devicons/firefox.svg",
        "Chrome" => "icons/devicons/chrome.svg",
        "Safari" => "icons/devicons/safari.svg",
        _ => null
    };

    /// <summary>The system's mark, from the same folder, or null for a system it has none for.</summary>
    /// <remarks>
    /// Apple's mark for macOS, iPhone and iPad: Devicons' macOS logo is a word, too small to read in a row.
    /// </remarks>
    public static string? SystemIconOf(string? userAgent) => SystemOf(userAgent) switch
    {
        "macOS" or "iPhone" or "iPad" => "icons/devicons/apple.svg",
        "Android" => "icons/devicons/android.svg",
        "Windows" => "icons/devicons/windows.svg",
        "Linux" => "icons/devicons/linux.svg",
        _ => null
    };

    private static string? Family(string? userAgent) => userAgent switch
    {
        null => null,
        _ when userAgent.Contains("Edg/", StringComparison.Ordinal) => "Edge",
        _ when userAgent.Contains("OPR/", StringComparison.Ordinal) => "Opera",
        _ when userAgent.Contains("Vivaldi/", StringComparison.Ordinal) => "Vivaldi",
        _ when userAgent.Contains("Firefox/", StringComparison.Ordinal) => "Firefox",
        _ when userAgent.Contains("Chrome/", StringComparison.Ordinal) => "Chrome",
        _ when userAgent.Contains("Safari/", StringComparison.Ordinal) => "Safari",
        _ => null
    };
}
