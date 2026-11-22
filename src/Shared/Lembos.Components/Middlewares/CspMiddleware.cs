using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Lembos.Components.Middlewares;

internal sealed class CspMiddleware(RequestDelegate next, CspPolicy policy)
{
    private readonly string _cspContentHttp = GenerateCspContent(policy, isHttps: false);
    private readonly string _cspContentHttps = GenerateCspContent(policy, isHttps: true);

    // Restated rather than shared with ServiceDefaults' copy. This library has no project references at all,
    // and taking one on the hosting package to deduplicate a single header string would point the dependency
    // the wrong way round — a UI component library reaching into service composition.
    private static readonly StringValues PermissionsPolicy =
        "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";

    private static string GenerateCspContent(CspPolicy policy, bool isHttps)
    {
        // script-src keeps 'unsafe-inline' for Blazor's startup bootstrap and hot reload. It no longer keeps
        // 'unsafe-eval': that was there for JsInteropCookieService, which drove every cookie operation through
        // eval() and has since been replaced by a JavaScript module taking arguments. The comment here used to
        // blame MudBlazor for it, which sent one investigation to the wrong place.
        //
        // style-src keeps 'unsafe-inline' for MudBlazor's dynamic theme styles, which are genuinely written as
        // inline style attributes at runtime.
        //
        // form-action is 'self' plus whatever origins the host names, and the distinction matters.
        //
        // It used to be '*', justified as needed for "OIDC flows (posting tokens to external Relying
        // Parties)". Narrowing it to a bare 'self' looked obviously right and was wrong: the Portal's OIDC
        // handler asks for response_mode=form_post, which is the ASP.NET Core default for the code flow, so
        // the Identity Server answers a successful authorization by rendering a self-submitting form that
        // POSTs the code to the Portal's /signin-oidc — a different origin. 'self' alone blocks that, and the
        // symptom is a sign-in that reaches the login page, accepts the password, and then stops.
        //
        // So the wildcard was load-bearing; it was just far wider than the one origin it needed. The Identity
        // Server passes its registered client origins here and the Portal passes the Identity Server's — its
        // sign-out form redirects to the end-session endpoint, and form-action governs redirects too.
        //
        // frame-ancestors is 'none' rather than 'self'. Nothing in this platform frames itself — there is not
        // an <iframe> in the solution — and an identity provider's login and consent screens are the textbook
        // clickjacking target.
        //
        // connect-src is stated rather than left to fall back on default-src, and the difference is not
        // cosmetic. Unset, it inherits 'self', which refuses blob: — and the specification explorer hands
        // RapiDoc its document through a blob URL, so every catalogued API rendered as "unable to load the
        // spec" with the reason only visible in the browser console.
        //
        // 'self' plus blob: and nothing else. A blob URL is the page's own bytes, already in memory and
        // already same-origin; permitting it grants no reach the document did not have. Cross-origin
        // documents are fetched by the server, which is why no host is named here — see ISpecDocumentFetcher
        // for why that is the better half of the trade.
        var content = "base-uri 'self'; " +
                      "connect-src 'self' blob:; " +
                      "object-src 'none'; " +
                      "script-src 'self' 'unsafe-inline'; " +
                      "style-src 'self' 'unsafe-inline'; " +
                      "font-src 'self' data: https://fonts.gstatic.com; " +
                      $"form-action {policy.FormAction}; " +
                      "frame-src 'none'; " +
                      "frame-ancestors 'none';";

        if (isHttps)
        {
            // Only allow https images when the site is served over https.
            content += " img-src data: https:;";
        }
        else
        {
            content += " img-src data: http: https:;";
        }

        // Blazor's SignalR connection is same-origin, so 'self' covers it.
        content += " default-src 'self';";

        return content;
    }

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.Headers[HeaderNames.ContentSecurityPolicy] = context.Request.IsHttps
            ? _cspContentHttps
            : _cspContentHttp;

        // Recommended best practice value: https://web.dev/articles/referrer-best-practices
        context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

        context.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        // DENY, matching frame-ancestors above. The two express the same rule to different browser
        // generations, and having them disagree meant the older header permitted what the newer one
        // refused.
        context.Response.Headers[HeaderNames.XFrameOptions] = "DENY";
        context.Response.Headers.Append("Permissions-Policy", PermissionsPolicy);

        return next(context);
    }
}


/// <summary>The parts of the Content-Security-Policy a host decides for itself.</summary>
/// <remarks>
/// Only <c>form-action</c>: which origins a page may submit a form to. The rest is the same for every UI this platform
/// serves.
/// </remarks>
internal sealed class CspPolicy(IEnumerable<string>? formActionOrigins)
{
    /// <summary>The <c>form-action</c> source list: always <c>'self'</c>, plus any origin the host names.</summary>
    public string FormAction { get; } = string.Join(
        ' ',
        new[] { "'self'" }.Concat(
            (formActionOrigins ?? [])
                .Select(origin => origin.Trim().TrimEnd('/'))
                .Where(origin => origin.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)));
}
