using System.Security.Claims;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Components.Authorization;

namespace Lembos.Portal.Components.Authorization;

/// <summary>
/// The circuit's signed-in person, carrying the permissions of their session's current token rather than the one
/// they signed in with.
/// </summary>
/// <remarks>
/// <para>
/// The framework sets the person from the request that opened the circuit, and again from the request that reconnects
/// it. That principal's permissions are read from the sign-in ticket's own copy of the access token, which no refresh
/// rewrites. Without this class, a role given or taken away would show in the Portal only after signing out. The API
/// would follow the change, but no <see cref="PermissionView"/> would.
/// </para>
/// <para>
/// So this class keeps the framework's principal as it is set. Pages read that principal with its permission claims
/// replaced by the ones given to <see cref="Apply"/>. The replacement applies to whichever principal was set last, so a
/// reconnect cannot put the sign-in's permissions back. Until something is applied, the framework's principal passes
/// through unchanged. A prerender also sees that unchanged principal.
/// </para>
/// </remarks>
public sealed class SessionAuthenticationStateProvider : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private readonly Lock _lock = new();
    private Task<AuthenticationState>? _signedIn;
    private IReadOnlySet<string>? _permissions;
    private Task<AuthenticationState>? _current;

    /// <summary>The permissions applied last, or null while the sign-in's own are in force.</summary>
    public IReadOnlySet<string>? Permissions
    {
        get
        {
            lock (_lock)
                return _permissions;
        }
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        lock (_lock)
        {
            return _current ?? throw new InvalidOperationException(
                $"{nameof(GetAuthenticationStateAsync)} was called before {nameof(SetAuthenticationState)}.");
        }
    }

    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        ArgumentNullException.ThrowIfNull(authenticationStateTask);

        Task<AuthenticationState> current;

        lock (_lock)
        {
            _signedIn = authenticationStateTask;
            current = _current = Overlay(authenticationStateTask, _permissions);
        }

        NotifyAuthenticationStateChanged(current);
    }

    /// <summary>
    /// Makes <paramref name="permissions"/> the person's permissions, and tells every page that reads them. Pages are
    /// not told when these permissions are already in force.
    /// </summary>
    public void Apply(IReadOnlySet<string> permissions)
    {
        Task<AuthenticationState> current;

        lock (_lock)
        {
            if (_permissions is { } held && held.SetEquals(permissions))
                return;

            _permissions = permissions;

            if (_signedIn is null)
                return;

            current = _current = Overlay(_signedIn, permissions);
        }

        NotifyAuthenticationStateChanged(current);
    }

    private static async Task<AuthenticationState> Overlay(
        Task<AuthenticationState> signedIn,
        IReadOnlySet<string>? permissions)
    {
        var state = await signedIn;

        if (permissions is null || state.User.Identity?.IsAuthenticated is not true)
            return state;

        // A clone, as the claims transformation makes one: the framework's principal is shared with whatever set it.
        var user = state.User.Clone();

        foreach (var identity in user.Identities)
        {
            foreach (var claim in identity.FindAll(LembosClaims.Permission).ToList())
                identity.TryRemoveClaim(claim);
        }

        if (user.Identity is ClaimsIdentity primary)
            primary.AddClaims(permissions.Order(StringComparer.Ordinal).Select(value => new Claim(LembosClaims.Permission, value)));

        return new AuthenticationState(user);
    }
}
