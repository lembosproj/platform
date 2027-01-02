using System.Threading.RateLimiting;
using Lembos.Identity.Server.Configuration;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Http.Features;

namespace Lembos.Identity.Server.Infrastructure.Identity;

internal static class SetupRateLimitingExtensions
{
    /// <summary>Per-address request limits on the paths that accept credentials.</summary>
    /// <remarks>
    /// Account lockout bounds guesses at one account. These limits bound one address that tries a password across many
    /// accounts.
    /// <para>
    /// A <b>global</b> limiter keyed on the path rather than a policy on an endpoint group: the sign-in form is a
    /// static Blazor page served by the component router, outside the minimal-API groups, so a group policy would miss
    /// it. <see cref="RateLimitingStartupFilter"/> places it ahead of OpenIddict's middleware, where a client secret is
    /// checked.
    /// </para>
    /// </remarks>
    extension(IServiceCollection services)
    {
        public void AddIdentityRateLimiting(IdentityServerConfig options)
        {
            // Behind the forwarded-headers filter, which is what makes the address below the client's rather
            // than the proxy's; ahead of everything else, OpenIddict's own filter included.
            var headers = -1;
            for (var index = 0; index < services.Count; index++)
            {
                if (services[index].ServiceType == typeof(IStartupFilter)
                    && services[index].ImplementationType == typeof(ForwardedHeadersStartupFilter))
                {
                    headers = index;
                }
            }

            services.Insert(headers + 1, ServiceDescriptor.Transient<IStartupFilter, RateLimitingStartupFilter>());
            services.AddSingleton(options.Identity.RateLimit);
            services.AddSingleton<RedemptionFailureLimiting>();

            services.AddRateLimiter(opt =>
            {
                opt.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                // Two limiters, chained: a request passes only if both budgets have room. The first is the
                // address's, which is what bounds a guessing run from one place; the second is the client's,
                // which is what bounds one spread across many — and what keeps a single machine's retry loop
                // from spending every address's budget on itself.
                var byAddress = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    var bucket = BucketFor(context.Request.Path);

                    // Everything else — static assets, the profile page, health probes — is unmetered. A limit
                    // there would cost a normal session nothing to exceed and tell an attacker nothing.
                    //
                    // A refresh, a code exchange or a token exchange too: only its failures spend this budget, and
                    // RedemptionFailureLimiting counts them (see ADR006).
                    if (bucket is null || bucket is Bucket.Token && RedeemsIssued(context))
                    {
                        return RateLimitPartition.GetNoLimiter(string.Empty);
                    }

                    var window = bucket is Bucket.Token
                        ? options.Identity.RateLimit.Token
                        : options.Identity.RateLimit.Interactive;

                    return RateLimitPartition.GetFixedWindowLimiter(
                        // The bucket is part of the key so the token endpoint's larger budget is not spent by
                        // traffic to the sign-in pages, and vice versa.
                        //
                        // Partitioning on the address means a shared egress IP shares a budget. The limits are
                        // set high enough that an office behind one NAT is not the constrained case; a guessing
                        // run is.
                        partitionKey: $"{bucket}|{DescribeAddress(context)}",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = window.PermitLimit,
                            Window = window.Window,
                            // No queue: a caller over the limit is told to slow down rather than parked on a
                            // thread, which would turn the limiter itself into the denial of service.
                            QueueLimit = 0
                        });
                });

                var byClient = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    // Only a token request names a client; the form has been read ahead of the limiter by
                    // RateLimitingStartupFilter, so reading it here costs nothing and blocks on nothing.
                    if (BucketFor(context.Request.Path) is not Bucket.Token || ClientOf(context) is not { } clientId)
                    {
                        return RateLimitPartition.GetNoLimiter(string.Empty);
                    }

                    // A code exchange has no window: each code is a sign-in the interactive budget already bounds. A
                    // refresh has its own, sized for every session the Portal holds, and so has a token exchange, which
                    // the MCP server makes for everybody whose tool is connected. The failures of all three spend the
                    // client's budget through RedemptionFailureLimiting (see ADR006).
                    if (GrantOf(context) is AuthorizationCode)
                    {
                        return RateLimitPartition.GetNoLimiter(string.Empty);
                    }

                    var (partition, window) = GrantOf(context) switch
                    {
                        RefreshToken => ($"refresh|{clientId}", options.Identity.RateLimit.Refresh),
                        TokenExchange => ($"exchange|{clientId}", options.Identity.RateLimit.Refresh),
                        _ => ($"client|{clientId}", options.Identity.RateLimit.Client)
                    };

                    return RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: partition,
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = window.PermitLimit,
                            Window = window.Window,
                            QueueLimit = 0
                        });
                });

                opt.GlobalLimiter = PartitionedRateLimiter.CreateChained(byAddress, byClient);

                opt.OnRejected = async (context, _) =>
                {
                    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    {
                        context.HttpContext.Response.Headers.RetryAfter =
                            ((int)retryAfter.TotalSeconds).ToString();
                    }

                    context.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger(nameof(SetupRateLimitingExtensions))
                        .LogWarning("Rate limit rejected {Method} {Path} from {Address} for client {ClientId}.",
                            context.HttpContext.Request.Method,
                            context.HttpContext.Request.Path,
                            DescribeAddress(context.HttpContext),
                            ClientOf(context.HttpContext) ?? "none");

                    await ValueTask.CompletedTask;
                };
            });
        }
    }

    private enum Bucket
    {
        /// <summary>Sign-in, password reset, consent and passkey challenges — a person at a keyboard.</summary>
        Interactive,

        /// <summary>The token endpoint, which also serves refresh grants from machines.</summary>
        Token
    }

    private static Bucket? BucketFor(PathString path) => path switch
    {
        _ when path.StartsWithSegments("/connect/token") => Bucket.Token,

        // Unmetered, deliberately. Both are client-authenticated calls from the platform's own services, and
        // introspection is made once per Orchestrator request from a handful of pod addresses — a budget sized
        // for a person would refuse the Orchestrator within a minute of real use, and one sized for it would
        // bound nothing. The secrets presented here are 32 generated bytes, which no online guessing reaches.
        _ when path.StartsWithSegments("/connect/introspect") || path.StartsWithSegments("/connect/revoke") => null,

        _ when path.StartsWithSegments("/account") || path.StartsWithSegments("/connect") => Bucket.Interactive,
        _ => null
    };

    internal static string DescribeAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private const string RefreshToken = "refresh_token";
    private const string AuthorizationCode = "authorization_code";
    private const string TokenExchange = "urn:ietf:params:oauth:grant-type:token-exchange";

    /// <summary>The grant a token request names, from the form the startup filter already read.</summary>
    internal static string? GrantOf(HttpContext context) =>
        context.Request.HasFormContentType
        && context.Features.Get<IFormFeature>()?.Form is { } form
        && form.TryGetValue("grant_type", out var grant)
            ? grant.ToString()
            : null;

    /// <summary>
    /// Whether a token request redeems what Identity issued: a refresh token, a sign-in's code, or a person's token that
    /// a machine exchanges to act for them.
    /// </summary>
    internal static bool RedeemsIssued(HttpContext context) =>
        GrantOf(context) is RefreshToken or AuthorizationCode or TokenExchange;

    /// <summary>The client a token request names, from the form the startup filter already read.</summary>
    /// <remarks>
    /// Whatever the request claims, not a proven identity: the limiter runs before OpenIddict checks the
    /// credential, which is the point. A caller naming somebody else's client spends that client's budget,
    /// and that is the same guessing run the budget exists to stop.
    /// </remarks>
    internal static string? ClientOf(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
            return null;

        return context.Features.Get<IFormFeature>()?.Form is { } form
            && form.TryGetValue("client_id", out var values)
            && values.ToString() is { Length: > 0 } clientId
            ? clientId
            : null;
    }
}
