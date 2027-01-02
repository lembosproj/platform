using System.Threading.RateLimiting;
using Lembos.Core.Configuration;
using Lembos.Identity.Server.Configuration;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// The address's and the client's budgets for failed redemptions of what Identity issued: a refresh token, a sign-in's
/// code, a person's token exchanged by a machine. Once a budget is spent, the next redemption is refused ahead of OpenIddict.
/// </summary>
/// <remarks>
/// Only failures count, because every Portal session redeems through one client from a few addresses (ADR006). A
/// grant's failure is known only once OpenIddict has answered it: a <c>400</c> or <c>401</c> spends, and an address or
/// client whose window is spent is refused before its next redemption reaches OpenIddict.
/// </remarks>
internal sealed class RedemptionFailureLimiting(
    RateLimitConfig config,
    ILogger<RedemptionFailureLimiting> logger) : IMiddleware, IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> _limiter = PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(
                $"address|{SetupRateLimitingExtensions.DescribeAddress(context)}",
                _ => Options(config.Token))),
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
            SetupRateLimitingExtensions.ClientOf(context) is { } clientId
                ? RateLimitPartition.GetFixedWindowLimiter($"client|{clientId}", _ => Options(config.Client))
                : RateLimitPartition.GetNoLimiter(string.Empty)));

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/connect/token") || !SetupRateLimitingExtensions.RedeemsIssued(context))
        {
            await next(context);
            return;
        }

        using (var room = _limiter.AttemptAcquire(context, permitCount: 0))
        {
            if (!room.IsAcquired)
            {
                Refuse(context, room);
                return;
            }
        }

        await next(context);

        if (context.Response.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status401Unauthorized)
            _limiter.AttemptAcquire(context, permitCount: 1).Dispose();
    }

    /// <summary>The global limiter's answer, so a client that handles one handles both.</summary>
    private void Refuse(HttpContext context, RateLimitLease refused)
    {
        if (refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();

        logger.LogWarning(
            "Refused a {Grant} grant from {Address} for client {ClientId}: too many have failed within the window.",
            SetupRateLimitingExtensions.GrantOf(context), SetupRateLimitingExtensions.DescribeAddress(context),
            SetupRateLimitingExtensions.ClientOf(context) ?? "none");

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
    }

    private static FixedWindowRateLimiterOptions Options(RateLimitWindow window) => new()
    {
        PermitLimit = window.PermitLimit,
        Window = window.Window,
        QueueLimit = 0
    };

    public void Dispose() => _limiter.Dispose();
}
