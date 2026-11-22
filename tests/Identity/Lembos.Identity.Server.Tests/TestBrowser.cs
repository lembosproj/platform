using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// The cookies a browser holds, by scheme, standing in for the cookie handlers: what is signed in to one
/// scheme is what the next request authenticates as.
/// </summary>
internal sealed class TestBrowser : IAuthenticationService
{
    private readonly Dictionary<string, AuthenticationTicket> _cookies = new(StringComparer.Ordinal);

    public bool Holds(string scheme) => _cookies.ContainsKey(scheme);

    public ClaimsPrincipal? Session(string scheme) => _cookies.TryGetValue(scheme, out var ticket) ? ticket.Principal : null;

    /// <summary>Closing the tab: the session goes, a persistent cookie such as "remember this browser" stays.</summary>
    public void EndSession()
    {
        _cookies.Remove(IdentityConstants.ApplicationScheme);
        _cookies.Remove(IdentityConstants.TwoFactorUserIdScheme);
    }

    /// <summary>Every cookie gone, as in a fresh private window.</summary>
    public void Clear() => _cookies.Clear();

    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
        Task.FromResult(scheme is not null && _cookies.TryGetValue(scheme, out var ticket)
            ? AuthenticateResult.Success(ticket)
            : AuthenticateResult.NoResult());

    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
    {
        _cookies[scheme!] = new AuthenticationTicket(principal, properties ?? new AuthenticationProperties(), scheme!);
        return Task.CompletedTask;
    }

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        _cookies.Remove(scheme!);
        return Task.CompletedTask;
    }

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
}
