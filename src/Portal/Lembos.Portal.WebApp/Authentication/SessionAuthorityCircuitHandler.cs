using Lembos.Portal.Components.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>Starts the circuit's <see cref="SessionAuthority"/> when the circuit opens.</summary>
/// <remarks>
/// Here rather than in a component, so it runs whatever the first page is. It runs before the first render, so a page
/// opened after a token was renewed elsewhere draws with that token's permissions from the start.
/// </remarks>
internal sealed class SessionAuthorityCircuitHandler(
    AuthenticationStateProvider authentication,
    SessionAuthority authority) : CircuitHandler
{
    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;

        if (user.FindFirst(PortalClaims.SessionId)?.Value is { Length: > 0 } sessionId && user.PrincipalId is { } personId)
            await authority.StartAsync(sessionId, personId);
    }
}
