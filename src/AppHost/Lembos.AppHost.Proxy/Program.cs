using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using Lembos.ServiceDefaults;
using Yarp.ReverseProxy.Configuration;

// The development gateway.
//
// One origin per service — https://portal.dev.localhost, https://identity.dev.localhost — in front of hosts
// whose own ports the app host allocates afresh on every run. That indirection is the point: an OpenID
// Connect issuer, a redirect URI and a CORS origin are all values a *browser* has to agree with a *server*
// about, and until now every one of them changed whenever a port did. Behind a gateway they are constants,
// which is also what they will be in front of an ingress.
//
// This host is development-only and deliberately thin. It terminates TLS, matches on Host, and forwards. It
// authenticates nobody, rewrites nothing, and holds no routing table of its own.
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services
    .AddReverseProxy()
    // From configuration rather than from code, because the app host is what knows the routes: it derives
    // them from the platform contract and sends them as ReverseProxy:* settings. YARP's own schema is used verbatim,
    // so what arrives here is the shape its documentation describes rather than a private dialect.
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    // Destinations are written as "http://identity" — a service name, not an address. This resolves them
    // through the same service discovery every other Lembos service uses, which is what lets the services
    // behind the gateway take a different port on every run without anything here being rewritten.
    .AddServiceDiscoveryDestinationResolver();

// The one setting of its own, bound and checked the way every other host binds its settings rather than read
// off IConfiguration where it is used: the app host sends it so the index page can spell the URLs it lists.
var gateway = builder.AddValidatedConfig<GatewayConfig>(GatewayConfig.SectionName, required: false);

var app = builder.Build();

app.MapDefaultEndpoints();

// An index of what this gateway serves, for whoever opens https://localhost:8433 out of habit. A 404 there is
// technically correct and tells them nothing; the one thing they need is the list of hostnames that do work.
//
// Constrained to the gateway's own address, and that constraint is load bearing rather than tidy. A literal
// "/" outranks the catch-all pattern every proxied route matches on, so without it this page answers the root
// of *every* published hostname — the Portal's landing page becomes this list, on a 200, with none of the
// Portal's security headers on it. Nothing fails; the wrong page is simply served, and only at "/".
app.MapGet("/", (IProxyConfigProvider provider) =>
{
    var hosts = provider.GetConfig().Routes
        .SelectMany(route => route.Match.Hosts ?? [])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase);

    var page = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>Lembos gateway</title>")
        .Append("<h1>Lembos development gateway</h1><ul>");

    foreach (var host in hosts)
    {
        var url = $"https://{host}:{gateway.HttpsPort}";
        page.Append($"<li><a href=\"{HtmlEncoder.Default.Encode(url)}\">{HtmlEncoder.Default.Encode(url)}</a></li>");
    }

    return Results.Content(page.Append("</ul>").ToString(), MediaTypeNames.Text.Html);
})
// Names only. A bracketed IPv6 literal is not a host pattern this policy can parse, and the failure is not
// a non-match — it throws while matching, so every request through the gateway answers 500.
.RequireHost("localhost", "127.0.0.1");

app.MapReverseProxy();

app.Run();

/// <summary>The port the published URLs carry, as the platform contract declares it.</summary>
internal sealed class GatewayConfig
{
    public const string SectionName = "Gateway";

    public int HttpsPort { get; set; } = 8433;
}
