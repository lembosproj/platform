using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Applies a reverse proxy's forwarded headers before any other middleware, including middleware this
/// application did not place.
/// </summary>
/// <remarks>
/// <c>app.UseForwardedHeaders()</c> in <c>Program.cs</c> is not first in the pipeline, whatever it looks like.
/// Anything registered through an <see cref="IStartupFilter"/> runs ahead of everything <c>Program.cs</c>
/// adds, and OpenIddict registers its server middleware exactly that way. Without this filter, the token,
/// authorization and discovery endpoints see the scheme of the proxy's connection, not the scheme the browser
/// used. They then answer <c>"This server only accepts HTTPS requests."</c> to a request made over HTTPS.
/// <para>
/// The problem stays hidden while every service binds TLS itself, because the connection really is HTTPS. It
/// appears as soon as a gateway terminates TLS. Every deployment of this platform does that, and so does local
/// development.
/// </para>
/// <para>
/// Registered at index 0 of the service collection, which puts it ahead of OpenIddict's own filter.
/// <c>CorsPreflightStartupFilter</c> in the Identity Server uses the same mechanism, for the same reason.
/// </para>
/// <para>
/// Public because a host that places its own middleware this early (Identity's rate limiter) has to place it
/// <em>behind</em> this one, so that the address it partitions on is the client's, not the proxy's. The host has
/// to name this type to find that position.
/// </para>
/// </remarks>
public sealed class ForwardedHeadersStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.UseForwardedHeaders();

            next(app);
        };
}
