using System.Text.Json;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Where a person is signed in — a row per browser, with the applications it has opened — and signing one browser
/// out, or every browser but this one.
/// </summary>
/// <remarks>
/// The browser is the session, not the application (ADR006). A browser's sign-in to this server is a
/// <see cref="BrowserSession"/>, and each application it opens gets an authorization tagged with that session
/// (<see cref="BrowserSessionProperty"/>). Tokens with no tag, from before the tagging or from a flow without a
/// browser, are listed together as an unrecorded browser rather than hidden, because they are still signed in.
/// </remarks>
internal sealed class SignedInSessions(
    UserManager<ApplicationUser> users,
    BrowserSessions browsers,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens)
{
    /// <summary>The authorization property naming the browser session its tokens were issued to.</summary>
    public const string BrowserSessionProperty = "lembos_browser_session";

    /// <summary>
    /// The browsers signed in here, this one first and then the most recently active, each with what it has opened;
    /// last, if any are left, the tokens no browser was recorded for.
    /// </summary>
    /// <param name="currentSession">This browser's session, so its row can say so.</param>
    public async Task<IReadOnlyList<SignedInBrowser>> ListAsync(
        ApplicationUser user,
        string? currentSession,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var subject = await users.GetUserIdAsync(user);
        var live = (await browsers.LiveForAsync(user.Id)).ToDictionary(session => session.Id, StringComparer.Ordinal);

        // Keyed by browser session; the empty key holds what no browser was recorded for.
        var opened = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var renewed = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        // Authorizations as well as tokens, because an application that keeps no refresh token — Temporal's web UI —
        // leaves nothing else behind to say the browser opened it.
        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await BrowserSessionOfAuthorizationAsync(authorization, cancellationToken) is { } session
                && live.ContainsKey(session)
                && await authorizations.HasStatusAsync(authorization, OpenIddictConstants.Statuses.Valid, cancellationToken)
                && await authorizations.GetApplicationIdAsync(authorization, cancellationToken) is { } applicationId)
            {
                Opened(session).Add(applicationId);
            }
        }

        var tagOf = new Dictionary<string, string?>(StringComparer.Ordinal);
        await foreach (var token in tokens.FindBySubjectAsync(subject, cancellationToken))
        {
            if (!await IsLiveRefreshTokenAsync(token, now, cancellationToken)
                || await tokens.GetApplicationIdAsync(token, cancellationToken) is not { } applicationId)
            {
                continue;
            }

            // A token tagged with a session that has ended is one its sign-out revoked or is about to; the browser
            // it belonged to is not signed in, so it is not listed as though it were.
            var session = await BrowserSessionOfAsync(token, tagOf, cancellationToken) ?? "";
            if (session.Length > 0 && !live.ContainsKey(session))
                continue;

            Opened(session).Add(applicationId);

            // An application renewing its session is the browser in use, though the browser itself has not been
            // back here: the Portal refreshes its tokens server to server while the person works in it.
            if (await tokens.GetCreationDateAsync(token, cancellationToken) is { } created
                && (!renewed.TryGetValue(session, out var latest) || created > latest))
            {
                renewed[session] = created;
            }
        }

        var names = new Dictionary<string, SignedInApplication?>(StringComparer.Ordinal);
        var rows = new List<SignedInBrowser>();

        foreach (var session in live.Values)
        {
            rows.Add(new SignedInBrowser(
                session.Id,
                BrowserDescription.BrowserOf(session.UserAgent),
                BrowserDescription.IconOf(session.UserAgent),
                BrowserDescription.SystemOf(session.UserAgent),
                BrowserDescription.SystemIconOf(session.UserAgent),
                session.Method,
                session.Address,
                session.SignedInAt,
                renewed.TryGetValue(session.Id, out var latest) && latest > session.LastSeenAt ? latest : session.LastSeenAt,
                session.Id == currentSession,
                await ApplicationsAsync(session.Id, names, cancellationToken)));
        }

        var ordered = rows.OrderByDescending(row => row.IsCurrent).ThenByDescending(row => row.LastActive).ToList();

        if (opened.ContainsKey(""))
        {
            ordered.Add(new SignedInBrowser(
                SessionId: null, "Unrecorded browser", Icon: null, System: null, SystemIcon: null, Method: null,
                Address: null, SignedInAt: null,
                renewed.TryGetValue("", out var latest) ? latest : null, IsCurrent: false,
                await ApplicationsAsync("", names, cancellationToken)));
        }

        return ordered;

        HashSet<string> Opened(string session) =>
            opened.TryGetValue(session, out var found) ? found : opened[session] = new HashSet<string>(StringComparer.Ordinal);

        async Task<IReadOnlyList<SignedInApplication>> ApplicationsAsync(
            string session,
            Dictionary<string, SignedInApplication?> known,
            CancellationToken token)
        {
            if (!opened.TryGetValue(session, out var ids))
                return [];

            var found = new List<SignedInApplication>();
            foreach (var id in ids)
            {
                if (!known.TryGetValue(id, out var application))
                    known[id] = application = await ApplicationAsync(id, token);

                if (application is not null)
                    found.Add(application);
            }

            return [.. found.OrderBy(application => application.Name, StringComparer.CurrentCulture)];
        }
    }

    /// <summary>
    /// Signs one browser out: its session ends, so its cookie is refused, and what its applications hold is revoked.
    /// </summary>
    /// <returns>False when the session is not the person's, or has already ended.</returns>
    public async Task<bool> SignOutBrowserAsync(
        ApplicationUser user,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (!await browsers.EndAsync(user.Id, sessionId))
            return false;

        await foreach (var authorization in authorizations.FindBySubjectAsync(
                           await users.GetUserIdAsync(user), cancellationToken))
        {
            if (await BrowserSessionOfAuthorizationAsync(authorization, cancellationToken) != sessionId)
                continue;

            if (await authorizations.GetIdAsync(authorization, cancellationToken) is { } authorizationId)
                await tokens.RevokeByAuthorizationIdAsync(authorizationId, cancellationToken);

            await authorizations.TryRevokeAsync(authorization, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Ends every session <paramref name="user"/> has but this browser's: every other browser, and what every
    /// application holds outside this one. The caller re-issues its own browser's cookie, which the moved stamp
    /// would otherwise end too.
    /// </summary>
    /// <remarks>
    /// This browser's applications stay signed in, as "everywhere else" promises. Tokens with no tag cannot be told
    /// apart, so they are revoked. Permanent authorizations stay, because one is also the record that a person let an
    /// agent act for them (DelegationGrants).
    /// </remarks>
    public async Task SignOutEverywhereElseAsync(
        ApplicationUser user,
        string? currentSession,
        CancellationToken cancellationToken = default)
    {
        await browsers.EndAllAsync(user.Id, except: currentSession);

        var subject = await users.GetUserIdAsync(user);
        var tagOf = new Dictionary<string, string?>(StringComparer.Ordinal);

        await foreach (var token in tokens.FindBySubjectAsync(subject, cancellationToken))
        {
            if (!await tokens.HasStatusAsync(token, OpenIddictConstants.Statuses.Valid, cancellationToken))
                continue;

            var session = await BrowserSessionOfAsync(token, tagOf, cancellationToken);
            if (session is not null && session == currentSession)
                continue;

            await tokens.TryRevokeAsync(token, cancellationToken);
        }

        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await BrowserSessionOfAuthorizationAsync(authorization, cancellationToken) is { } session
                && session != currentSession)
            {
                await authorizations.TryRevokeAsync(authorization, cancellationToken);
            }
        }

        await users.UpdateSecurityStampAsync(user);
    }

    private async Task<SignedInApplication?> ApplicationAsync(string applicationId, CancellationToken cancellationToken) =>
        await applications.FindByIdAsync(applicationId, cancellationToken) is { } application
        && await applications.GetClientIdAsync(application, cancellationToken) is { } clientId
            ? new SignedInApplication(clientId, await applications.GetDisplayNameAsync(application, cancellationToken) ?? clientId)
            : null;

    /// <summary>
    /// The browser session a token was issued to, through its authorization, cached per authorization.
    /// </summary>
    private async Task<string?> BrowserSessionOfAsync(
        object token,
        Dictionary<string, string?> tagOf,
        CancellationToken cancellationToken)
    {
        if (await tokens.GetAuthorizationIdAsync(token, cancellationToken) is not { } authorizationId)
            return null;

        if (tagOf.TryGetValue(authorizationId, out var known))
            return known;

        var session = await authorizations.FindByIdAsync(authorizationId, cancellationToken) is { } authorization
            ? await BrowserSessionOfAuthorizationAsync(authorization, cancellationToken)
            : null;

        tagOf[authorizationId] = session;
        return session;
    }

    private async Task<string?> BrowserSessionOfAuthorizationAsync(object authorization, CancellationToken cancellationToken) =>
        (await authorizations.GetPropertiesAsync(authorization, cancellationToken))
        .TryGetValue(BrowserSessionProperty, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    /// <remarks>
    /// Both spellings of the type: OpenIddict has stored it as the bare hint and as the token-type URN in different
    /// releases, and rows written by either may be in the table. A redeemed refresh token is not live — each use
    /// replaces it — so what remains valid is one per browser still signed in.
    /// </remarks>
    private async Task<bool> IsLiveRefreshTokenAsync(object token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await tokens.HasTypeAsync(token,
                [OpenIddictConstants.TokenTypeHints.RefreshToken, OpenIddictConstants.TokenTypeIdentifiers.RefreshToken],
                cancellationToken)
            || !await tokens.HasStatusAsync(token, OpenIddictConstants.Statuses.Valid, cancellationToken))
        {
            return false;
        }

        return await tokens.GetExpirationDateAsync(token, cancellationToken) is not { } expires || expires > now;
    }
}

/// <summary>A browser signed in to this server, as the sessions table shows it.</summary>
/// <param name="SessionId">Its browser session; null for the row of tokens that no browser was recorded for.</param>
/// <param name="Browser">"Chrome", from what it said it was when it signed in.</param>
/// <param name="Icon">The browser's logo, or null to show a generic one.</param>
/// <param name="System">"macOS", or null when it did not say.</param>
/// <param name="LastActive">When it was last seen here, or when an application last renewed from it.</param>
internal sealed record SignedInBrowser(
    string? SessionId,
    string Browser,
    string? Icon,
    string? System,
    string? SystemIcon,
    string? Method,
    string? Address,
    DateTimeOffset? SignedInAt,
    DateTimeOffset? LastActive,
    bool IsCurrent,
    IReadOnlyList<SignedInApplication> Applications)
{
    /// <summary>"Chrome on macOS": how a sentence about it names it.</summary>
    public string Name => System is null ? Browser : $"{Browser} on {System}";
}

/// <summary>An application a browser has opened.</summary>
internal sealed record SignedInApplication(string ClientId, string Name);
