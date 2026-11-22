namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Runs the rate limiter ahead of OpenIddict's middleware.</summary>
/// <remarks>
/// OpenIddict's own <see cref="IStartupFilter"/> places its middleware before anything <c>Program.cs</c> adds, and that
/// middleware checks client secrets. A <c>UseRateLimiter()</c> in <c>Program.cs</c> would never see a guess at
/// <c>/connect/token</c>.
/// <para>
/// Placed directly behind the forwarded-headers filter, because the limiter partitions on the client's address and
/// only that filter turns the proxy's address into the client's. This early is safe because the limiter is global and
/// keyed on the path, so it needs no routing.
/// </para>
/// </remarks>
internal sealed class RateLimitingStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            // The form of a token request, read before the limiter so that it can partition on the client
            // named in it without a synchronous body read — which Kestrel refuses. Parsed once here and
            // cached on the request's form feature, which is where OpenIddict reads it from afterwards.
            app.Use(async (context, pipeline) =>
            {
                if (context.Request.Path.StartsWithSegments("/connect/token") && context.Request.HasFormContentType)
                {
                    try
                    {
                        await context.Request.ReadFormAsync(context.RequestAborted);
                    }
                    catch (InvalidDataException)
                    {
                        // Malformed; OpenIddict answers it as such. Nothing for the limiter to key on.
                    }
                }

                await pipeline(context);
            });

            app.UseRateLimiter();

            // After the limiter, which leaves refreshes and code exchanges alone unless they fail, and ahead of
            // OpenIddict, which is what decides that they did.
            app.UseMiddleware<RedemptionFailureLimiting>();

            next(app);
        };
    }
}
