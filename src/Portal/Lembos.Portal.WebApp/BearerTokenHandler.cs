using System.Net;
using System.Net.Http.Headers;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.WebApp.Authentication;
using Microsoft.AspNetCore.Components.Authorization;

namespace Lembos.Portal.WebApp;

/// <summary>
/// Attaches the signed-in user's access token to every Orchestrator call.
/// </summary>
/// <remarks>
/// The Portal acts as the person on every read and write, so the Orchestrator's permission, ownership and policy checks
/// all apply to the person who clicked (ADR006). Its only identity of its own is the watcher (ADR013).
/// <para>
/// The session id comes from two places because the Portal runs in two. The initial page load has an
/// <c>HttpContext</c>. An interactive page runs on a circuit, which has none, so the principal comes from the circuit's
/// scope.
/// </para>
/// </remarks>
public sealed class BearerTokenHandler(
    IHttpContextAccessor accessor,
    CircuitServicesAccessor circuitServices,
    PortalAccessTokenProvider tokens,
    ILogger<BearerTokenHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var sessionId = await GetSessionIdAsync();

        // Said out loud, because the alternative is a 401 that looks like the Orchestrator refusing a token
        // rather than the Portal never having sent one. Those have completely different causes and the
        // response body is identical, so without this line the investigation starts in the wrong service.
        //
        // Warning rather than Information: a signed-in person whose calls go out anonymous cannot use the
        // Portal at all, and nothing else in the request will say so.
        if (sessionId is not { Length: > 0 })
        {
            logger.LogWarning(
                "No session id on the current principal, so {Method} {Uri} is refused here, unsent. The ticket "
                + "predates this build's session model, or the principal was resolved from neither a request nor "
                + "a circuit.",
                request.Method, request.RequestUri);

            return Refused(request);
        }

        string? token;

        try
        {
            token = await tokens.GetAccessTokenAsync(sessionId, cancellationToken);
        }
        catch (TokenRenewalDeferredException deferred)
        {
            // Identity is busy and the token has run out: this request fails, unsent, and says when to try again, and the
            // session goes on (see PortalAccessTokenProvider).
            logger.LogInformation("{Method} {Uri} is refused unsent: {Reason}", request.Method, request.RequestUri, deferred.Message);

            var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            unavailable.Headers.RetryAfter = new RetryConditionHeaderValue(deferred.RetryAfter);
            return unavailable;
        }

        if (token is not { Length: > 0 })
        {
            // The session is over: the provider ended it, ticket and all. The open page is told and reloads into
            // sign-in (PortalSession); a page still loading is challenged at its next load (EndedSessions).
            circuitServices.Services?.GetService<PortalSession>()?.End();

            return Refused(request);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// The Orchestrator's answer to a request without a token, given here without asking it.
    /// </summary>
    /// <remarks>
    /// Never sent. The Orchestrator counts every 401 against the caller's address, and the Portal is one address for
    /// everybody on the pod. One ended session whose page kept loading would spend that budget, and every person's
    /// reads would then come back 429.
    /// </remarks>
    private static HttpResponseMessage Refused(HttpRequestMessage request) =>
        new(HttpStatusCode.Unauthorized) { RequestMessage = request };

    /// <summary>
    /// The session id, from wherever the principal currently lives.
    /// </summary>
    private async Task<string?> GetSessionIdAsync()
    {
        // The request path: a page load, a sign-in callback, anything with an HttpContext.
        if (accessor.HttpContext is { User: { } user })
            return user.FindFirst(PortalClaims.SessionId)?.Value;

        // The circuit path: no request behind it, so the principal comes from the circuit's own scope.
        if (circuitServices.Services?.GetService<AuthenticationStateProvider>() is not { } provider)
            return null;

        var state = await provider.GetAuthenticationStateAsync();

        return state.User.FindFirst(PortalClaims.SessionId)?.Value;
    }
}

/// <summary>Claims the Portal adds to its own cookie principal. Never issued to anybody.</summary>
public static class PortalClaims
{
    /// <summary>
    /// Identifies this sign-in, and nothing else. The key under which the session's tokens are held.
    /// </summary>
    /// <remarks>
    /// An opaque id rather than the token, because a claim cannot be updated, and an id discloses nothing if the
    /// principal is ever serialised somewhere it should not be.
    /// </remarks>
    public const string SessionId = "portal:sid";
}
