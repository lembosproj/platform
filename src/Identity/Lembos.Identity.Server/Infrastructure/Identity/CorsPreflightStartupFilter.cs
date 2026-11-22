namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Runs the CORS middleware ahead of OpenIddict's.</summary>
/// <remarks>
/// OpenIddict's own <see cref="IStartupFilter"/> places its middleware before anything <c>Program.cs</c> adds, so it
/// would answer a browser's preflight for <c>/connect/token</c> with a 400 and no <c>Access-Control-Allow-Origin</c>.
/// Registered at index 0, ahead of OpenIddict's filter, with the real CORS middleware and the configured policy.
/// </remarks>
internal sealed class CorsPreflightStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            // Safe this early because the default policy is applied globally: only per-endpoint policies need
            // routing to have run first, and none are used here.
            app.UseCors();

            next(app);
        };
    }
}
