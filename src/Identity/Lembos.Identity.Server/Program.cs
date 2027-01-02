using Lembos.Identity.Server.Components;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.ServiceDefaults;
using Lembos.WorkflowTriggers;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ── Configuration ──
// Everything this service reads, bound and checked in one place. See AddIdentityServerConfiguration for why
// Identity keeps a single validated root where the other services use per-section types.
var options = builder.AddIdentityServerConfiguration();

// A Temporal client and no worker, which is the split ADR007 draws for every service: starting a workflow
// is not executing one, and the definitions live in the platform Worker.
//
// This host used to run a worker for one workflow — self-registration — and that is gone for good.
// What came back is the other half of the question it was answering. Directory-sourced onboarding owns both
// writes from outside both services and needs nothing from here, but a self-managed installation still has
// one local commit worth announcing: an invited person signing in for the first time. That activation and
// the record that the Orchestrator owes one commit together, through the trigger table below — see
// AccountActivation — rather than through a workflow started hopefully somewhere near the save.
builder.AddServiceDefaults();
builder.Services.AddWebComponents();
builder.Services.AddDefaultCors(options.Cors.AllowedOrigins);
builder.AddHeadersForwarding();
builder.Services.AddAuthServices(options);

builder.AddPersistence(optionsBuilder =>
{
    optionsBuilder.UseOpenIddict();
});

// The trigger table's writer and its dispatcher, plus the Temporal client the dispatcher starts workflows
// with. After AddPersistence because it wraps that DbContext.
builder.AddWorkflowTriggers<ApplicationDbContext>();

builder.Services.AddIdentityServices(options, builder.Environment.IsDevelopment());

builder.Services.AddCorsPreflightHandler();
builder.Services.AddIdentityRateLimiting(options);
builder.Services.AddOpenIdConnectServices(options, builder.Environment.IsDevelopment());

var app = builder.Build();

// The forwarded headers are applied ahead of every line below, and ahead of OpenIddict's own middleware,
// by the startup filter AddHeadersForwarding installs — which is the only placement that works, since a call
// here would run after OpenIddict had already decided the request arrived over plain HTTP.
app.UseSession();

app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseHsts();

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// CORS is applied by a startup filter that runs ahead of OpenIddict's middleware (AddCorsPreflightHandler),
// because a preflight for the token endpoint would otherwise never reach it. Calling UseCors again here would
// only add a second pass over the same policy. The rate limiter is placed the same way, for the same reason
// (RateLimitingStartupFilter): a client secret is checked in OpenIddict's middleware, and a UseRateLimiter here
// counted only what got past it.

app.UseAntiforgery();

// The clients' origins, so the form_post authorization response can reach them — the same list the CORS policy
// uses, the origins this server is deployed to talk to. And the sign-in providers', because signing in or linking
// through one is a form post redirected to it (see ExternalProviderConfig.AuthorizationOrigin).
app.MapWebComponents(
    formActionOrigins:
    [
        .. options.Cors.AllowedOrigins.Split(
            ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        .. options.Identity.ExternalProviders.Values
            .Where(provider => provider.Enabled)
            .Select(provider => provider.AuthorizationOrigin)
            .OfType<string>()
    ],
    consentRedirects:
    [
        .. options.OpenIdConnect.Applications.Values
            .Where(application => application.HasOrigin)
            .SelectMany(application => application.RedirectSources)
    ]);
app.MapDefaultEndpoints();
app.MapIdentityEndpoints();
// Account lifecycle for the Directory Synchronizer. Gated by a permission no person holds, on the
// validation scheme rather than this host's default cookie, and bound to the internal port when one is
// configured.
app.MapAdminEndpoints(options);
app.MapOpenIdConnectEndpoints();

app.Run();
