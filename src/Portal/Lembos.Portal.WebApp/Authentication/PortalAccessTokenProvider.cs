using System.Collections.Concurrent;
using System.Net;
using Lembos.Identity.Client;
using Lembos.Portal.WebApp.Configuration;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Hands out a currently-valid access token for a session, refreshing it when it has expired.
/// </summary>
/// <remarks>
/// A Blazor circuit makes no HTTP requests, so the cookie handler's <c>OnValidatePrincipal</c> never refreshes the
/// token of an open page. Without this the token expires after about five minutes, and every call from the page fails
/// while the page still looks signed in.
/// <para>
/// A singleton with one gate per session, because a refresh token may be single-use. Two concurrent refreshes race, and
/// the loser writes back a token that Identity has already invalidated.
/// </para>
/// <para>
/// <b>Only a refusal ends a session</b> (see ADR006). When Identity is busy (<c>429</c>) or failing (<c>5xx</c>), the
/// token in hand is kept while it lasts. Identity is not asked again for that session until the wait it named has
/// passed.
/// </para>
/// </remarks>
public sealed class PortalAccessTokenProvider(
    IHttpClientFactory clients,
    PortalTokenStore store,
    ITicketStore tickets,
    OidcClientConfig identity,
    TimeProvider time,
    ILogger<PortalAccessTokenProvider> logger)
{
    /// <summary>The client used to reach Identity's token endpoint; registered in composition.</summary>
    public const string ClientName = "identity-token";

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    /// <summary>Until when Identity asked not to be asked again, per session.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _waits = new(StringComparer.Ordinal);

    /// <summary>
    /// A usable access token, or null when the session can no longer produce one.
    /// </summary>
    /// <remarks>
    /// On null the session has ended, ticket and all. The caller refuses its request without sending it and tells the
    /// open page, which reloads into sign-in (PortalSession, EndedSessions).
    /// </remarks>
    /// <exception cref="TokenRenewalDeferredException">
    /// The token has expired and Identity asked to be asked later. The request fails, but the session goes on.
    /// </exception>
    public async Task<string?> GetAccessTokenAsync(string sessionId, CancellationToken cancellationToken) =>
        (await ObtainAsync(sessionId, replacing: null, cancellationToken))?.AccessToken;

    /// <summary>
    /// A new token in place of <paramref name="replacing"/> now, rather than when it expires, for permissions that
    /// changed after it was issued.
    /// </summary>
    /// <returns>
    /// The token in force afterwards: the new one, one that another call renewed meanwhile, or the same one while
    /// Identity asks to wait. Null once the session has ended.
    /// </returns>
    public async Task<TokenSet?> RenewAsync(string sessionId, string replacing, CancellationToken cancellationToken)
    {
        try
        {
            return await ObtainAsync(sessionId, replacing, cancellationToken);
        }
        catch (TokenRenewalDeferredException)
        {
            // The token being replaced has expired as well; the next call that needs one asks again.
            return await store.GetAsync(sessionId, cancellationToken);
        }
    }

    /// <summary>The token set in force, refreshed first when it is due or is the one being replaced.</summary>
    private async Task<TokenSet?> ObtainAsync(string sessionId, string? replacing, CancellationToken cancellationToken)
    {
        if (await store.GetAsync(sessionId, cancellationToken) is not { } tokens)
            return await WithoutTokensAsync(sessionId);

        if (!Due(tokens, replacing))
            return tokens;

        var gate = _gates.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));

        // Whether this call is the one that ended the session, so the gate can be dropped with it.
        //
        // Without this the dictionary only ever shrinks on an explicit sign-out, and most sessions do not end
        // that way — people close the tab. Every session that expired quietly left a SemaphoreSlim behind in
        // a singleton, so the process accumulated one per sign-in for as long as it ran.
        var ended = false;

        await gate.WaitAsync(cancellationToken);
        try
        {
            // Re-read inside the gate: while this call was queued another may have refreshed already, and
            // spending the refresh token a second time would invalidate the one just issued.
            if (await store.GetAsync(sessionId, cancellationToken) is not { } current)
            {
                ended = true;
                return await WithoutTokensAsync(sessionId);
            }

            if (!Due(current, replacing))
                return current;

            if (_waits.TryGetValue(sessionId, out var until) && time.GetUtcNow() < until)
                return Usable(current, until);

            if (current.RefreshToken is not { Length: > 0 } refreshToken)
            {
                // No refresh token means the session simply ends when the access token does. Dropping the
                // entry now makes the cookie's own validation notice on the next request and sign the person
                // out, rather than leaving them apparently signed in and unable to do anything.
                logger.LogInformation("Session {SessionId} has no refresh token; it cannot be extended.", sessionId);
                await EndAsync(sessionId, cancellationToken);
                ended = true;

                return null;
            }

            var (refreshed, wait) = await RefreshAsync(refreshToken, cancellationToken);

            if (wait is { } deferred)
            {
                var retryAt = time.GetUtcNow().Add(deferred);
                _waits[sessionId] = retryAt;

                return Usable(current, retryAt);
            }

            if (refreshed is null)
            {
                await EndAsync(sessionId, cancellationToken);
                ended = true;

                return null;
            }

            _waits.TryRemove(sessionId, out _);
            await store.SetAsync(sessionId, refreshed, cancellationToken);

            return refreshed;
        }
        finally
        {
            gate.Release();

            // Removed only by the call that ended the session, and only after the gate is released — a
            // concurrent caller may still be queued on this instance, and disposing it under them would throw
            // where the correct answer is simply "this session is over".
            // Only this instance: a call that ended the session before may have dropped it, and a later call may
            // already have made a new one.
            if (ended && _gates.TryRemove(new KeyValuePair<string, SemaphoreSlim>(sessionId, gate)))
                gate.Dispose();

            if (ended)
                _waits.TryRemove(sessionId, out _);
        }
    }

    private bool Due(TokenSet tokens, string? replacing) =>
        tokens.NeedsRefresh(time) || replacing is not null && tokens.AccessToken == replacing;

    /// <summary>The token in hand while Identity asks to wait, for as long as it is still accepted.</summary>
    private TokenSet Usable(TokenSet current, DateTimeOffset retryAt) =>
        time.GetUtcNow() < current.ExpiresAt
            ? current
            : throw new TokenRenewalDeferredException(retryAt - time.GetUtcNow());

    /// <summary>
    /// Ends a session whose cookie is signed in but whose tokens are gone, before the gate or inside it.
    /// </summary>
    /// <remarks>
    /// Logged rather than returned quietly, because from the outside it looks the same as a token that was attached
    /// and refused: both answer 401 on a page that still looks signed in. When the Portal once seemed to stop
    /// refreshing, this was the exit that fired, and the silence sent the search to refresh code that had never run.
    /// The ticket goes too, or the cookie would
    /// keep a signed-in look that no request can use (PortalSession).
    /// </remarks>
    private async Task<TokenSet?> WithoutTokensAsync(string sessionId)
    {
        logger.LogWarning(
            "Session {SessionId} is authenticated but holds no tokens, so it is ended. The cookie has "
            + "outlived the tokens it was issued with.", sessionId);

        await tickets.RemoveAsync(DistributedCacheTicketStore.KeyFor(sessionId));
        return null;
    }

    /// <summary>
    /// Ends a session that Identity will no longer extend: its tokens, and its sign-in ticket with them.
    /// </summary>
    /// <remarks>
    /// The ticket too, because the cookie's own check asks only whether a session id is present. Without its ticket the
    /// next request is anonymous and is challenged (PortalSession).
    /// </remarks>
    private async Task EndAsync(string sessionId, CancellationToken cancellationToken)
    {
        await store.RemoveAsync(sessionId, cancellationToken);
        await tickets.RemoveAsync(DistributedCacheTicketStore.KeyFor(sessionId));
    }

    /// <summary>Removes a session's tokens. Called on sign-out.</summary>
    public async Task RevokeAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await store.RemoveAsync(sessionId, cancellationToken);

        _gates.TryRemove(sessionId, out var gate);
        gate?.Dispose();
        _waits.TryRemove(sessionId, out _);
    }

    /// <summary>
    /// A new token set. Or none, with how long to wait when Identity is busy or failing rather than refusing.
    /// </summary>
    private async Task<(TokenSet? Tokens, TimeSpan? Wait)> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var tokens = new TokenClient(clients.CreateClient(ClientName), new Uri(identity.Url), time);

        var response = await tokens.RequestAsync(
            ClientCredential.Secret(identity.ClientId, identity.ClientSecret),
            TokenGrant.Refresh(refreshToken),
            cancellationToken);

        if (response.Status is HttpStatusCode.TooManyRequests || (int)response.Status >= 500)
        {
            // A second when Identity names no wait: long enough not to be the loop it is refusing, short enough that
            // a page waiting on it is not left failing for longer than Identity asked.
            var wait = response.RetryAfter is { } named && named > TimeSpan.Zero ? named : TimeSpan.FromSeconds(1);

            logger.LogWarning(
                "Refresh deferred by the Identity Server: {Status} {Refusal}. Asking again in {Wait}.",
                response.Status, response.Describe(), wait);

            return (null, wait);
        }

        if (!response.Issued)
        {
            // Expected, not exceptional: a revoked grant, a signed-out session or an expired refresh token
            // all land here, and the answer to each is the same — this session is over. Logged at
            // information because it is a normal end of life, not a fault to investigate.
            logger.LogInformation(
                "Refresh refused by the Identity Server: {Status} {Refusal}", response.Status, response.Describe());

            return (null, null);
        }

        // The issuer may or may not rotate the refresh token. Keeping the old one when none is returned is
        // required — discarding it would end the session at the next refresh for no reason.
        var rotated = response.RefreshToken ?? refreshToken;

        // A response without expires_in is unusual; a short assumption costs one extra refresh, where a long one
        // would hand out a dead token for however long it was wrong by.
        var lifetime = response.ExpiresIn ?? TimeSpan.FromMinutes(5);

        return (new TokenSet(response.AccessToken!, rotated, time.GetUtcNow().Add(lifetime)), null);
    }
}

/// <summary>
/// The session's token has expired and Identity asked to be asked later. This request fails, but the session goes on.
/// </summary>
public sealed class TokenRenewalDeferredException(TimeSpan retryAfter)
    : Exception($"The Identity Server is busy; the session's token is renewed in {Math.Ceiling(retryAfter.TotalSeconds)} s.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
