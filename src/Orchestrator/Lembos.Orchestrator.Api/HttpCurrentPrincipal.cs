using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.ServiceDefaults.Api.Auth;

namespace Lembos.Orchestrator.Api;

/// <summary>
/// The one thing the Application layer cannot register for itself: who is calling.
/// </summary>
/// <remarks>
/// <para>
/// Read from the validated token's claims, which is why it belongs to the transport. The Orchestrator does not
/// authenticate anybody. It uses the claims that the Identity Server signed (ADR002).
/// </para>
/// <para>
/// Resolved once per request and cached, so the three authorization layers cannot see different answers within one
/// request. If each layer read the claims again, the values would be the same today, but they could quietly differ
/// as soon as anything derived them.
/// </para>
/// </remarks>
internal sealed class HttpCurrentPrincipal : ICurrentPrincipal
{
    // Public because the container activates it. An internal constructor compiles, registers, and then fails
    // at provider construction with "no suitable constructor" — which no test that substitutes its own
    // ICurrentPrincipal can see.
    public HttpCurrentPrincipal(IHttpContextAccessor accessor)
    {
        var user = accessor.HttpContext?.User;

        if (user?.Identity?.IsAuthenticated != true)
        {
            // An unauthenticated request still gets a principal, carrying nothing. It reaches no command,
            // because the permission behavior refuses a request whose principal holds no permission — the
            // absence of a principal is not a special case anybody has to remember to handle.
            PrincipalId = null;
            Permissions = [];
            ActorId = null;
            return;
        }

        PrincipalId = user.GetPrincipalId();
        Permissions = user.GetPermissions();
        ActorId = user.GetActorId();
    }

    public Guid? PrincipalId { get; }

    public IReadOnlyCollection<Permission> Permissions { get; }

    public Guid? ActorId { get; }
}
