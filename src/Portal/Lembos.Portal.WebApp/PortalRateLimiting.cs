using System.Threading.RateLimiting;
using RateLimitConfig = Lembos.Portal.WebApp.Configuration.RateLimitConfig;

namespace Lembos.Portal.WebApp;

/// <summary>
/// Per-address limits on the Portal's own endpoints, the way Identity limits its credential paths.
/// </summary>
/// <remarks>
/// A global limiter keyed on the path rather than a policy per endpoint, because the OpenID Connect callbacks are
/// answered inside the authentication middleware, where no endpoint policy sees them. <c>UseRateLimiter</c> must run
/// after the forwarded-headers filter, so the address is the browser's.
/// </remarks>
internal static class PortalRateLimiting
{
    extension(IServiceCollection services)
    {
        public void AddPortalRateLimiting(RateLimitConfig config) =>
            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    // Pages, static assets, the circuit's own traffic and health probes are unmetered — see
                    // RateLimitConfig for why the circuit is.
                    if (BucketFor(context.Request.Path) is not { } bucket)
                        return RateLimitPartition.GetNoLimiter(string.Empty);

                    var window = bucket is Bucket.Hub ? config.Hub : config.SignIn;

                    return RateLimitPartition.GetFixedWindowLimiter(
                        // The bucket is part of the key, so reconnecting tabs do not spend the budget for signing in.
                        partitionKey: $"{bucket}|{AddressOf(context)}",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = window.PermitLimit,
                            Window = window.Window,
                            // Told to slow down rather than parked on a thread, which would make the limiter the
                            // denial of service.
                            QueueLimit = 0
                        });
                });

                options.OnRejected = async (context, ct) =>
                {
                    var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                        ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                        : 1;

                    context.HttpContext.Response.Headers.RetryAfter = seconds.ToString();

                    context.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger(nameof(PortalRateLimiting))
                        .LogWarning("Rate limit rejected {Method} {Path} from {Address}.",
                            context.HttpContext.Request.Method,
                            context.HttpContext.Request.Path,
                            AddressOf(context.HttpContext));

                    // A body, so the status-code pages leave it alone: they re-execute only a bodyless error, and
                    // this one re-executed would be the not-found page answering a sign-in.
                    await context.HttpContext.Response.WriteAsync(
                        $"Too many requests from this address. Try again in {seconds} seconds.", ct);
                };
            });
    }

    private enum Bucket
    {
        /// <summary>Signing in and out, including the callbacks Identity sends the browser back to.</summary>
        SignIn,

        /// <summary>Opening a circuit.</summary>
        Hub
    }

    private static Bucket? BucketFor(PathString path) => path switch
    {
        _ when path.StartsWithSegments("/account")
               || path.StartsWithSegments("/signin-oidc")
               || path.StartsWithSegments("/signout-callback-oidc") => Bucket.SignIn,
        _ when path.StartsWithSegments("/_blazor/negotiate") => Bucket.Hub,
        _ => null
    };

    private static string AddressOf(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
