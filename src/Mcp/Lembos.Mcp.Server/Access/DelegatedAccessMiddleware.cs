using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Net.Http.Headers;
using OpenIddict.Abstractions;

namespace Lembos.Mcp.Server.Access;

/// <summary>Gives each request the access it reads with, or asks the person to sign in again.</summary>
/// <remarks>
/// A person who withdrew their agreement holds a token that is still valid and can no longer be exchanged. Answered as
/// 401, so their tool sends them to sign in, and Identity asks them to agree again.
/// </remarks>
internal sealed class DelegatedAccessMiddleware(RequestDelegate next, TokenExchange exchange)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity is not { IsAuthenticated: true })
        {
            await next(context);
            return;
        }

        if (TokenOf(context.Request) is not { } token
            || !ActingClients.In(context.User.FindFirstValue(LembosClaims.MayAct))
                .Contains(BuiltInServiceAccounts.AgentRunner.ClientId, StringComparer.Ordinal))
        {
            await context.ChallengeAsync();
            return;
        }

        DelegatedAccess? access;

        try
        {
            access = await exchange.ForAsync(token, ExpiryOf(context.User), context.RequestAborted);
        }
        catch (IdentityUnavailableException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "5";
            return;
        }

        if (access is null)
        {
            await context.ChallengeAsync();
            return;
        }

        context.Features.Set(access);
        await next(context);
    }

    // Read from the header alone: the specification refuses a token anywhere else, such as in the address.
    internal static string? TokenOf(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers[HeaderNames.Authorization], out var header)
        && string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? header.Parameter
            : null;

    private static DateTimeOffset ExpiryOf(ClaimsPrincipal person) =>
        person.GetExpirationDate()
        ?? (long.TryParse(person.FindFirstValue("exp"), CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue);
}
