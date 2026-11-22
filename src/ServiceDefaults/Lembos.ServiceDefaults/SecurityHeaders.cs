using Microsoft.AspNetCore.Builder;

namespace Lembos.ServiceDefaults;

public static class SecurityHeaders
{
    /// <summary>
    /// The device permissions no service here asks for, denied to every origin.
    /// </summary>
    /// <remarks>
    /// Public because the UI hosts' own CSP middleware writes the same value. With one string, the two cannot
    /// come to disagree about which device features a page may use.
    /// </remarks>
    public const string PermissionsPolicy =
        "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";

    private const string ContentSecurityPolicy =
        "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    extension(WebApplication app)
    {
        /// <summary>
        /// Response headers that narrow what a browser will do with a response.
        /// </summary>
        /// <remarks>
        /// Middleware rather than an endpoint filter, so the headers are also on responses that no endpoint
        /// produced. A 404 for an unmatched route, or a 401 from the authentication handler, never reaches a filter.
        /// <para>
        /// The policy is deliberately strict for an API. An API returns JSON, so it needs no scripts, no frames and
        /// no device permissions. A service that serves a UI needs its own policy and should not take this one.
        /// Those hosts use <c>UseCspMiddleware</c> from Lembos.Components instead.
        /// </para>
        /// </remarks>
        public WebApplication UseApiSecurityHeaders()
        {
            app.Use(async (context, next) =>
            {
                // Set on the way in rather than after the response: once the body has begun, headers are
                // already on the wire and appending them silently does nothing.
                var headers = context.Response.Headers;

                headers.TryAdd("X-Content-Type-Options", "nosniff");
                headers.TryAdd("X-Frame-Options", "DENY");
                headers.TryAdd("Content-Security-Policy", ContentSecurityPolicy);
                headers.TryAdd("Referrer-Policy", "no-referrer");
                headers.TryAdd("Permissions-Policy", PermissionsPolicy);
                headers.TryAdd("Cross-Origin-Resource-Policy", "same-origin");

                await next(context);
            });

            return app;
        }
    }
}
