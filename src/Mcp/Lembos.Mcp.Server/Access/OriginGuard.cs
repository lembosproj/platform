using Microsoft.Net.Http.Headers;

namespace Lembos.Mcp.Server.Access;

/// <summary>Refuses a request another site's page sent, as the MCP specification asks.</summary>
/// <remarks>An AI tool is not a page and sends no <c>Origin</c>, so none is let through.</remarks>
internal static class OriginGuard
{
    extension(WebApplication app)
    {
        public void UseOriginGuard(string ownOrigin)
        {
            var own = new Uri(ownOrigin).GetLeftPart(UriPartial.Authority);

            app.Use(async (context, next) =>
            {
                var origin = context.Request.Headers[HeaderNames.Origin].ToString();

                if (origin.Length > 0 && !string.Equals(origin, own, StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await next(context);
            });
        }
    }
}
