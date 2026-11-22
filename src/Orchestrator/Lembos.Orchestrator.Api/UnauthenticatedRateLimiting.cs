using System.Text.Json;
using System.Threading.RateLimiting;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.Api;

/// <summary>
/// A limit per address on requests that end without a principal. Once an address reaches it, its requests are refused
/// before authentication.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why before authentication.</b> A token is introspected at Identity on its first use (see ADR009), and Identity
/// does not rate-limit introspection because this service is its only caller. So a request that carries an invented
/// token costs a round trip to Identity, and a loop of such requests is a load test of Identity run through this API.
/// Refusing an address before its next token is sent anywhere is what limits that. Refusing afterwards would only
/// limit the 401s.
/// </para>
/// <para>
/// <b>Why counted afterwards.</b> Which requests are unauthenticated is known only once authentication has run. The
/// address alone cannot be the limit: the Portal is one address for everybody on a pod, so every person's reads would
/// share it. Only a request answered with <c>401</c>, refused because it has no principal, counts against the limit.
/// An address that has reached the limit for its window is refused before authentication, whatever its next request
/// carries. A <c>500</c> does not count: when Identity is unreachable, nobody is guessing tokens. Counting it would
/// leave every Portal pod refused for a window after an outage had ended.
/// </para>
/// <para>
/// It limits the same way Identity limits its credential endpoints: a partitioned fixed window keyed on the client's
/// address, after the forwarded-headers filter has set that address to the client's. But it does not use
/// <c>UseRateLimiter</c>, which decides before a request runs. A lease of zero permits asks whether the address has
/// room left without using any.
/// </para>
/// </remarks>
internal sealed class UnauthenticatedRateLimiting(
    RateLimitConfig config,
    ILogger<UnauthenticatedRateLimiting> logger) : IMiddleware, IDisposable
{
    /// <summary>
    /// Where <c>MapGraphQL</c> serves the two schemas. Health probes and other paths are not counted.
    /// </summary>
    private static readonly string[] GraphQLPaths = [PublicSurface.PublicPath, PublicSurface.InternalPath];

    private readonly PartitionedRateLimiter<HttpContext> _limiter =
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(AddressOf(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = config.Unauthenticated.PermitLimit,
                Window = config.Unauthenticated.Window,
                QueueLimit = 0
            }));

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!GraphQLPaths.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            await next(context);
            return;
        }

        using (var room = _limiter.AttemptAcquire(context, permitCount: 0))
        {
            if (!room.IsAcquired)
            {
                await RefuseAsync(context, room);
                return;
            }
        }

        await next(context);

        if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            _limiter.AttemptAcquire(context, permitCount: 1).Dispose();
    }

    /// <summary>
    /// A <c>429</c> that carries the same error as a principal gets over its limit, so one client handles both.
    /// </summary>
    private async Task RefuseAsync(HttpContext context, RateLimitLease refused)
    {
        var seconds = RateLimitedException.SecondsOf(
            refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : null) ?? 1;

        logger.LogWarning(
            "Refused a request from {Address}: it has failed to authenticate {PermitLimit} times within {Window}.",
            AddressOf(context), config.Unauthenticated.PermitLimit, config.Unauthenticated.Window);

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = seconds.ToString();
        context.Response.ContentType = "application/graphql-response+json; charset=utf-8";

        await using var json = new Utf8JsonWriter(context.Response.Body);

        json.WriteStartObject();
        json.WriteStartArray("errors");
        json.WriteStartObject();
        json.WriteString(
            "message",
            $"Too many requests from this address have failed to authenticate. Try again in {seconds} seconds.");
        json.WriteStartObject("extensions");
        json.WriteString("code", OrchestratorErrorFilter.RateLimited);
        json.WriteNumber(OrchestratorErrorFilter.RetryAfterExtension, seconds);
        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteEndArray();
        json.WriteEndObject();

        await json.FlushAsync(context.RequestAborted);
    }

    private static string AddressOf(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    public void Dispose() => _limiter.Dispose();
}
