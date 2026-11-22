using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Authorization;

/// <summary>A session's access token, and the permissions it carries.</summary>
public sealed record SessionToken(string AccessToken, IReadOnlySet<string> Permissions);

/// <summary>The tokens a signed-in session holds, as the Portal's host keeps them.</summary>
public interface ISessionTokens
{
    /// <summary>The token in force for the session, or null once the session has ended.</summary>
    Task<SessionToken?> CurrentAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Asks Identity for a token to replace <paramref name="replacing"/>. It answers with the token in force
    /// afterwards: the new one, one that another call renewed in the meantime, or the same one when Identity said to
    /// wait. Null once the session has ended.
    /// </summary>
    Task<SessionToken?> RenewAsync(string sessionId, SessionToken replacing, CancellationToken cancellationToken);
}

/// <summary>What a person may do as the Orchestrator holds it, and whether Identity holds it yet.</summary>
/// <param name="AwaitsIdentitySync">
/// True when Identity has not yet taken a change to the person, or to a role they hold. A token issued now would carry
/// the access as it was before the change.
/// </param>
/// <param name="RoleIds">The roles they hold, each of which may change what they may do.</param>
public sealed record PersonAccess(IReadOnlySet<string> Permissions, bool AwaitsIdentitySync, IReadOnlyList<Guid> RoleIds);

/// <summary>Reads a person's access from the Orchestrator.</summary>
public interface IPersonAccessReader
{
    /// <summary>The person's access, or null when the Orchestrator has no such person to read.</summary>
    Task<PersonAccess?> ReadAsync(Guid personId, CancellationToken cancellationToken);
}

/// <summary>
/// Keeps the circuit's permissions the same as those of the current token of the person's session. It renews that
/// token once Identity holds a change to what the person may do.
/// </summary>
/// <remarks>
/// <para>
/// <b>When.</b> It follows the person and every role they hold. A role assigned or removed, the person archived, or a
/// role's permissions changed is announced twice: when the Orchestrator commits the change, and when the sync confirms
/// that Identity took it (ADR007). Each announcement re-reads the person's access. A token is asked for only when no
/// sync is awaited and the Orchestrator's permissions differ from the token's. A token asked for earlier would carry
/// the same permissions again. If a token were asked for on every announcement, a profile edit would cost a token.
/// </para>
/// <para>
/// <b>What changes.</b> The renewed token's permissions are applied to the circuit, so every
/// <see cref="PermissionView"/> shows or hides its action in place and every page re-reads (LembosComponentBase). The
/// API needs nothing from here: it introspects every token against Identity, and a new token is one its cache has not
/// seen.
/// </para>
/// <para>
/// There is one per circuit, started by the host when the circuit opens. The access is read as the Portal's watcher,
/// not as the person, because somebody whose roles were all taken away can no longer read their own access.
/// </para>
/// </remarks>
public sealed class SessionAuthority(
    SessionAuthenticationStateProvider authentication,
    ISessionTokens tokens,
    IPersonAccessReader access,
    IEntityActivityHub hub,
    ILogger<SessionAuthority> logger) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    // Taken once, when started: a sync already under way when the circuit closes reads it after the source is gone.
    private CancellationToken _stopping;
    private ActivityWatcher? _watcher;
    private string _session = string.Empty;
    private Guid _person;

    /// <summary>
    /// How long the watcher waits after the first announcement of a burst before it reads the access once.
    /// </summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Applies the session's current token, then follows the person and checks their access once. Later calls do
    /// nothing.
    /// </summary>
    /// <remarks>
    /// The token is applied first and awaited, so a page opened after a renewal elsewhere renders with the renewed
    /// token. The check runs in the background, so a slow Orchestrator delays no circuit.
    /// </remarks>
    public async Task StartAsync(string sessionId, Guid personId)
    {
        if (_watcher is not null)
            return;

        _session = sessionId;
        _person = personId;
        _stopping = _stop.Token;
        _watcher = new ActivityWatcher(hub, logger, work => work(), () => { }, SyncAsync, _stopping) { Settle = Settle };

        if (await tokens.CurrentAsync(_session, _stopping) is { } current)
            authentication.Apply(current.Permissions);

        _watcher.Follow("person", [ActivityKey.Entity(personId)]);
        _watcher.Resync();
    }

    private async Task SyncAsync()
    {
        if (await tokens.CurrentAsync(_session, _stopping) is not { } token)
            return;

        if (await access.ReadAsync(_person, _stopping) is { } now)
        {
            _watcher?.Follow("roles", now.RoleIds.Select(ActivityKey.Entity));

            if (!now.AwaitsIdentitySync && !now.Permissions.SetEquals(token.Permissions))
            {
                logger.LogInformation(
                    "{PersonId}'s access changed and Identity holds it; renewing session {SessionId}'s token.",
                    _person, _session);

                token = await tokens.RenewAsync(_session, token, _stopping) ?? token;
            }
        }

        authentication.Apply(token.Permissions);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }
}
