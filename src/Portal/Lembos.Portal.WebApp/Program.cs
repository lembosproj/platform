using System.Security.Claims;
using Lembos.Components;
using Lembos.Core.Authorization;
using Lembos.Core.Http;
using Lembos.Identity.Client;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Authorization;
using Lembos.Portal.Components.Configuration;
using Lembos.Portal.Components.Reference;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;
using Lembos.Portal.WebApp;
using Lembos.Portal.WebApp.Authentication;
using Lembos.Portal.WebApp.Components;
using Lembos.Portal.WebApp.Configuration;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddHeadersForwarding();

// ── Configuration ──
// Everything this Portal reads, bound and checked in one pass before anything is composed against it — the
// same shape the Orchestrator, the Worker and Identity use. Composition below takes what it needs from the
// result; nothing reaches for IConfiguration again.
var config = builder.AddPortalConfiguration();

// ── Session storage ──
// The signed-in ticket lives here, not in the cookie. See DistributedCacheTicketStore: the tokens plus a
// permission claim per permission overflow the request header limit, and the symptom is 431s on static
// assets rather than anything that looks like an auth failure.
builder.AddRedisDistributedCache("cache");

// The connection the key ring below is kept on. AddRedisDistributedCache registers an IDistributedCache and
// nothing else; Data Protection needs the multiplexer itself.
builder.AddRedisClient("cache");

// ── Data Protection ──
// The Portal had none of this, and it issues an encrypted authentication cookie and an antiforgery token on
// every session. Left on the framework default the key ring lives in the container: it dies with the pod, so
// a restart signs everybody out, and two replicas never agree on a key, so a cookie issued by one is refused
// by the next. The Identity Server has always been configured this way — the host with the same exposure and
// none of the treatment was this one.
//
// Redis rather than a database, because the Portal owns no database. The same store already holds the
// session tickets and tokens, so it is already the thing whose availability a session depends on.
//
// The application name is pinned because it salts key derivation: changing it invalidates every payload
// protected under the old one.
const string dataProtectionApplicationName = "Lembos.Portal";
const string dataProtectionKeyRing = "portal:dataprotection-keys";

var dataProtection = builder.Services.AddDataProtection().SetApplicationName(dataProtectionApplicationName);

// Encrypted at rest when a certificate is supplied, exactly as Identity does it — and here the store is what
// makes it necessary. Identity's ring sits in a database nothing else connects to; this one sits in Redis,
// under a fixed key name, in the instance the Portal shares with Identity. Beside it are this session's
// access and refresh tokens, encrypted with this very ring. Unprotected, the ciphertext and the key that
// undoes it are one read apart, which is the exposure PortalTokenStore was given a protector to close.
//
// UnprotectKeysWithAnyCertificate names the same certificate so that turning this on is not a flag day: keys
// written before it stay readable in plaintext, keys written after are encrypted, and nobody is signed out
// by the change.
if (config.DataProtection.HasKeyProtectionCertificate)
{
    var keyProtection = config.DataProtection.GetKeyProtectionCertificate();

    dataProtection
        .ProtectKeysWithCertificate(keyProtection)
        .UnprotectKeysWithAnyCertificate(keyProtection);
}

// Bound through the options pipeline rather than PersistKeysToStackExchangeRedis, which wants a live
// connection while the container is still being built. This resolves the multiplexer from the container that
// ends up owning it.
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConnectionMultiplexer>((options, redis) =>
        options.XmlRepository = new RedisXmlRepository(() => redis.GetDatabase(), dataProtectionKeyRing));

// ── Sign-in: the Portal is an OAuth *client*, not a resource server ──
// It performs a code flow against Identity and holds the resulting tokens in an encrypted cookie. It never
// validates a token itself, which is why it takes none of the ServiceDefaults.Api wiring.
const string cookieNamePrefix = ".Lembos.Portal.";
builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = cookieNamePrefix + CookieAuthenticationDefaults.AuthenticationScheme;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        // Sliding, so an operator watching a rollout is not signed out mid-deployment. Identity gives this client
        // refresh tokens of the same eight hours (its appsettings, RefreshTokenLifetime), so a session that lapses
        // here does not leave a token behind there.
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);

        // A ticket that carries no session id is not a session this build can serve.
        //
        // It is what a cookie issued by an earlier build looks like: the ticket still deserializes, the
        // principal is intact, and the person stays signed in — against a session for which no tokens were
        // ever stored, because the code that stores them did not exist when they signed in. Every Orchestrator
        // call from that session then goes out unauthenticated and comes back 401, on a page that renders the
        // full administrator surface, because the permission claims are read from the ticket's own copy of a
        // long-expired access token.
        //
        // Rejecting here turns that dead end into a sign-in. It is a claim check rather than a lookup in the
        // token store on purpose: this runs on every authenticated request, static assets included, and the
        // ticket store already costs one round trip per request — a second one to answer a question the
        // principal already answers is a per-asset cost for nothing.
        options.Events.OnValidatePrincipal = async context =>
        {
            if (context.Principal?.FindFirst(PortalClaims.SessionId) is not null)
                return;

            context.RejectPrincipal();

            // Removes the ticket as well as the cookie, so the rejected session cannot be resurrected by a
            // stale cookie in another tab.
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        };
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = config.Identity.Url;
        options.ClientId = config.Identity.ClientId;
        options.ClientSecret = config.Identity.ClientSecret;

        options.ResponseType = "code";
        options.UsePkce = true;
        // Tokens are kept so the client can attach one to an Orchestrator call; the Portal itself never reads
        // their contents.
        options.SaveTokens = true;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.MapInboundClaims = false;

        options.Scope.Clear();
        foreach (var scope in config.Identity.Scopes)
            options.Scope.Add(scope);

        // Keep every claim the userinfo endpoint returns.
        //
        // The handler does not do this by default: it merges only keys that have a matching ClaimAction, and
        // there is none for name, email or role. So the Portal fetched userinfo, threw away almost all of it,
        // and rendered a profile card with nothing in it but the subject id — which reads as a broken session
        // rather than as claims that were collected and dropped.
        //
        // MapAll rather than a MapJsonKey per claim, because the set is Identity's to decide: a claim added
        // there should appear here without this file having to be edited to allow it. Arrays are expanded to
        // one claim per value, which is what makes the role chips work.
        // Merge what userinfo returns, key by key.
        //
        // The handler merges nothing by default: it copies only keys that have a matching ClaimAction, and
        // there is none for name, email or role — so the response was fetched and thrown away, leaving a
        // principal carrying nothing but "sub".
        //
        // Named keys rather than MapAll, because role is an array and MapAll would stringify it into a claim
        // whose value is the literal text ["Administrator"]. See JsonArrayClaimAction for why MapAllExcept
        // is not the way to suppress that.
        options.ClaimActions.MapJsonKey("name", "name");
        options.ClaimActions.MapJsonKey("preferred_username", "preferred_username");
        options.ClaimActions.MapJsonKey("email", "email");
        options.ClaimActions.Add(new JsonArrayClaimAction("role", "role"));

        options.TokenValidationParameters = new TokenValidationParameters
        {
            NameClaimType = "name",
            RoleClaimType = "role"
        };

        // A sign-in that cannot be finished here comes back with nothing to match it against: the login page left
        // open past the correlation cookie's lifetime, or a state protected with keys this Portal no longer has, as
        // after its data protection keys were reset or another installation issued it. That is not an error to show:
        // the reader is sent back where they were going, which signs them in afresh. Any other failure at the
        // identity provider still surfaces.
        options.Events.OnRemoteFailure = context =>
        {
            if (context.Failure?.Message is not { } failure
                || !(failure.StartsWith("Correlation failed", StringComparison.Ordinal)
                     || failure.StartsWith("Unable to unprotect the message.State", StringComparison.Ordinal)))
            {
                return Task.CompletedTask;
            }

            // Local only: "//host" and "/\\host" are read by a browser as another site.
            var returnTo = context.Properties?.RedirectUri is { Length: > 1 } uri
                           && uri[0] == '/' && uri[1] is not ('/' or '\\')
                ? uri
                : "/";

            context.Response.Redirect(returnTo);
            context.HandleResponse();
            return Task.CompletedTask;
        };

        options.Events.OnTokenValidated = async context =>
        {
            // One sign-in, one session id, and the tokens go to the store under it.
            //
            // Not onto the principal. A claim cannot be rewritten, so a token placed there is frozen at
            // sign-in and stops working when it expires a few minutes later — with the page still looking
            // signed in, because the principal is intact and only the token is stale. The id is stable for
            // the life of the session and points at something refreshable.
            if (context.TokenEndpointResponse is not { AccessToken.Length: > 0 } response)
                return;

            var sessionId = Guid.NewGuid().ToString("N");

            var lifetime = int.TryParse(response.ExpiresIn, out var seconds)
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.FromMinutes(5);

            var store = context.HttpContext.RequestServices.GetRequiredService<PortalTokenStore>();
            var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();

            await store.SetAsync(
                sessionId,
                new TokenSet(response.AccessToken, response.RefreshToken, clock.GetUtcNow().Add(lifetime)),
                context.HttpContext.RequestAborted);

            context.Principal?.AddIdentity(new ClaimsIdentity([new Claim(PortalClaims.SessionId, sessionId)]));
        };
    });

// Bound after the scheme is added, because the store is resolved from the container the scheme cannot see
// while it is being configured.
builder.Services.AddSingleton<ITicketStore, DistributedCacheTicketStore>();
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<ITicketStore>((options, store) => options.SessionStore = store);

// Permissions live on the access token, not the identity token; without this the permission gate hides
// every action from everybody. See PermissionClaimsTransformation.
builder.Services.AddTransient<IClaimsTransformation, PermissionClaimsTransformation>();

// ── Specification documents ──
//
// Read by the server, not by the reader's browser. The Portal's CSP names no external host in connect-src,
// so a cross-origin fetch is refused before it leaves — and naming hosts there would still not reach one
// that serves no CORS headers, which most internal ones do not. Fetching here also means one read per
// document rather than one per reader.
//
// Redirects are not followed by the handler: each hop is re-checked against the same host rules as the
// first, and a handler that followed them automatically would walk a public URL to one pointing at the
// loopback interface.
builder.Services.AddHttpClient(SpecDocumentFetcher.ClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        // Nothing about a public specification needs the server's cookies or credentials, and sending them
        // is how a fetch of catalogue data turns into an authenticated request somewhere unintended.
        UseCookies = false,
        UseDefaultCredentials = false,
        Credentials = null
    });

// No cache registration here: it holds documents in the Redis the Portal already has, registered above as
// an IDistributedCache. A per-process cache would mean one fetch of the same document per replica, and
// none of them surviving a deployment.
builder.Services.AddSingleton<ISpecDocumentFetcher, SpecDocumentFetcher>();

builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAntiforgery(opt => { opt.Cookie.Name = cookieNamePrefix + "Antiforgery"; });

// ── The Orchestrator ──
builder.Services.AddHttpContextAccessor();

// Lets the token handler reach the circuit's services. HttpClient handler chains are built in their own
// scope and cached across users, so a scoped dependency there would serve one person's token to another.
builder.Services.AddSingleton<CircuitServicesAccessor>();

// Per circuit: the open page's session, which the token handler ends when Identity stops extending it, and which
// the layout answers by reloading into sign-in.
builder.Services.AddScoped<PortalSession>();

// The session's tokens, and the thing that keeps them alive. Singletons: the store is stateless over Redis,
// and the provider holds one refresh gate per session so concurrent calls cannot each spend the refresh
// token — a page loading three lists at once is exactly that race.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PortalTokenStore>();
builder.Services.AddSingleton<PortalAccessTokenProvider>();

// Who owns a person's details, for the pages that offer to edit them. Registered as the bound instance
// rather than through IOptions, matching how the rest of this host's configuration reaches its consumers:
// the value is read once at startup and cannot change while the process runs.
builder.Services.AddSingleton(config.UserManagement);
builder.Services.AddSingleton<IPortalConfiguration>(config);
builder.Services.AddSingleton<UserManagementPolicy>();

// Its own client, without the bearer handler: obtaining a token must not require one.
builder.Services.AddHttpClient(PortalAccessTokenProvider.ClientName);
builder.Services.AddScoped<CircuitHandler, CircuitServicesAccessorHandler>();

builder.Services.AddTransient<BearerTokenHandler>();
builder.Services.AddOrchestratorGraphQLClient(
    config.Services.Orchestrator,
    // Every call carries the signed-in user's token, so the Orchestrator's three authorization layers see the
    // real principal. Without this the Portal would be an unauthenticated caller and every request would 401.
    client => client.AddHttpMessageHandler<BearerTokenHandler>());

// The API reference's console, which sends what a person typed as that person. Its own client, so every request it
// sends carries the console's mark, and the Orchestrator charges it to the person rather than to the Portal (ADR009).
builder.Services.AddScoped<ApiConsoleRunner>();
builder.Services.AddSingleton(new PlatformApiAddress(
    config.Services.OrchestratorPublic is { Length: > 0 } origin ? $"{origin.TrimEnd('/')}/graphql" : null,
    config.Services.McpPublic is { Length: > 0 } mcp ? $"{mcp.TrimEnd('/')}/mcp" : null));
builder.Services.AddHttpClient(ApiConsoleRunner.ClientName, client =>
    {
        client.BaseAddress = new Uri($"{config.Services.Orchestrator.TrimEnd('/')}/graphql");
        client.DefaultRequestHeaders.Add(ApiConsole.Header, "true");
    })
    .AddHttpMessageHandler<BearerTokenHandler>();


// The person's unread count, kept current through the hub below: every inbox on one stream the watcher holds, each
// circuit answering to its own person's id (ADR019).
builder.Services.AddScoped<InboxFeed>();

// ── Keeping up ──
// What every page follows: the entities and types it shows, announced by the Orchestrator after each commit
// (ADR013). One upstream stream per key per pod rather than one per circuit per thing on screen, which is
// why it does not carry the signed-in person's token. It travels as
// the Portal's own watcher — a declared service account holding every read and nothing else — because an
// announcement is an opaque id, a type and a version, and every read it provokes is still made as the
// person, save the person's own access (below). The watcher signs its token requests with the key the app host
// supplies, the way the Worker does.
var watcher = BuiltInServiceAccounts.PortalWatcher.ClientId;

builder.Services.AddServiceAccountToken(
    watcher,
    SigningKey.FromPem(config.Identity.WatcherPrivateKey),
    new Uri(config.Identity.Url),
    [TokenGrant.PlatformScope]);

// Subscriptions are the internal schema's, on the Orchestrator's internal listener (ADR009), which the Portal reaches as
// its watcher alone (ADR006).
var internalGraphQL = new Uri($"{config.Services.OrchestratorInternal.TrimEnd('/')}/internal/graphql");

builder.Services.AddHttpClient(EntityActivityStream.ClientName, client => client.BaseAddress = internalGraphQL)
    .WithServiceAccountToken(watcher);

builder.Services.AddSingleton<IEntityActivityStream, EntityActivityStream>();
builder.Services.AddSingleton<IEntityActivityHub, EntityActivityHub>();

// A running run's transcript, the same way: one stream per run per pod, as the watcher, for every page showing it.
// A client of its own, because it holds a response open for the length of a Terraform apply and must not inherit a
// request timeout sized for a query; GraphQLEventStream says why both streams are written by hand.
builder.Services.AddHttpClient(ExecutionLogStream.ClientName, client => client.BaseAddress = internalGraphQL)
    .WithServiceAccountToken(watcher);

builder.Services.AddKeyedSingleton<IExecutionLogStream, ExecutionLogStream>(ExecutionLogHub.Upstream);
builder.Services.AddSingleton<IExecutionLogStream, ExecutionLogHub>();

// What a person may do, read as the watcher on their behalf — they may no longer be able to read it themselves — so
// their circuit renews its token once Identity holds a change (SessionAuthority).
builder.Services.AddOrchestratorInternalGraphQLClient(
    config.Services.OrchestratorInternal,
    client => client.WithServiceAccountToken(watcher));

builder.Services.AddSingleton<IPersonAccessReader, PersonAccessReader>();
builder.Services.AddSingleton<ISessionTokens, PortalSessionTokens>();
builder.Services.AddScoped<SessionAuthority>();
builder.Services.AddScoped<CircuitHandler, SessionAuthorityCircuitHandler>();

// What the open sheet edits, so it can say when that moved underneath it. Per circuit, like the dialogs.
builder.Services.AddScoped<EditedEntity>();

// Whether the page on screen is reading, for the bar under the app bar. Per circuit, like the page.
builder.Services.AddScoped<PageActivity>();

// ── UI ──
builder.Services.AddLembosComponents();

// The Portal's JavaScript module, one import per circuit rather than one per component that needs it.
builder.Services.AddScoped<PortalInterop>();
builder.Services.AddScoped<DialogKeyRegistry>();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// The circuit's person with their session's current permissions over the sign-in's (SessionAuthenticationStateProvider).
// After the framework's own registration, so this is the provider resolved, and under both names: the framework sets
// the person through the one, every page reads them through the other.
builder.Services.AddScoped<SessionAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(services =>
    services.GetRequiredService<SessionAuthenticationStateProvider>());
builder.Services.AddScoped<IHostEnvironmentAuthenticationStateProvider>(services =>
    services.GetRequiredService<SessionAuthenticationStateProvider>());

// Signing in and opening circuits, per address. Nothing on the circuit itself: see RateLimitConfig.
builder.Services.AddPortalRateLimiting(config.RateLimit);

var app = builder.Build();

// Forwarded headers are already applied by this point, by the startup filter AddHeadersForwarding installs.

// ── Browser protections ──
// The Portal served none of these. The middleware has always been in Lembos.Components, and the Identity
// Server has always called it — so the host with an eight-hour session and the whole administrative surface
// on it was the one shipping without a Content-Security-Policy, without X-Frame-Options, and without
// nosniff. Nothing here is new code; the call was simply never made.
//
// Ahead of UseStatusCodePages so that error responses carry the headers too, which is the case an endpoint
// filter cannot reach.
//
// Identity's origin is a form-action source because sign-out is a form whose response redirects there.
// Browsers apply form-action to every redirect a submission follows, so with 'self' alone the redirect from
// /account/logout to the end-session endpoint is blocked in the browser: the local cookie is gone, but the
// page does not move and the issuer's session stays open.
app.UseCspMiddleware(new Uri(config.Identity.Url).GetLeftPart(UriPartial.Authority));

// Header only, and skipped for localhost by the framework's own excluded-hosts list, so this is safe to
// state unconditionally the way Identity does. HTTPS *redirection* is deliberately not added: this host is
// reached through the app host's proxy and an ingress in every other environment, and forcing the redirect
// here would answer the plain-HTTP health probe with a 307.
app.UseHsts();

// Re-executed against the Portal's own not-found page rather than answered with the framework's line of text: an
// address opened directly, refreshed or followed from a stale link is exactly where a reader needs the rail and a
// way back. Only bodyless errors are re-executed, and nothing this host maps returns one on purpose.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// Ahead of authentication, which is where the OpenID Connect callbacks are answered — a limiter behind it would
// never see a code being redeemed. Behind the browser protections, so a refusal carries them too.
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();
app.ChallengeEndedSessions();

// After authentication, not before it. ASP.NET Core requires that order — the antiforgery token is bound to
// the authenticated user, so validating it against a principal that has not been established yet checks the
// token against nobody.
app.UseAntiforgery();

app.MapStaticAssets();
app.MapDefaultEndpoints();
app.MapApiContract();
// AddAdditionalAssemblies as well as the Router's own parameter, and both are load-bearing. The Router's
// covers navigation *within* an established circuit; this one covers endpoint discovery for the first
// request, which is how a page is reached by URL. With only the former, every module page renders correctly
// once you are inside the app and 404s if you open it directly, refresh it, or follow a link into it.
app.MapRazorComponents<Portal>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies([.. PortalModules.Assemblies]);

// Sign-in. RedirectToLogin sends unauthenticated page loads here, so without it every anonymous arrival is
// a 404 rather than a challenge — which reads as a broken link rather than as a sign-in that never fired.
//
// The return URL is kept relative and resolved against this host: an absolute one taken from the query is an
// open redirect, and a sign-in page is exactly where that gets exploited.
app.MapGet("/account/login", (string? returnUrl) =>
    Results.Challenge(
        new AuthenticationProperties
        {
            RedirectUri = string.IsNullOrWhiteSpace(returnUrl) || !Uri.IsWellFormedUriString(returnUrl, UriKind.Relative)
                ? "/"
                : returnUrl
        },
        [OpenIdConnectDefaults.AuthenticationScheme]));

// Sign-out. All three of these are the same act, and leaving any one out leaves something behind: the cookie
// keeps the browser signed in, the Identity sign-out keeps the session at the issuer, and the tokens sit in
// Redis until their eight-hour lease runs out — still usable by anyone who can reach the store, for a session
// the person believes they ended.
//
// POST, not GET. Signing out changes state, and as a GET it was reachable by anything that could make the
// browser issue one — an <img src> on another site is enough. Being logged out is an annoyance rather than a
// compromise, which is why this sat in the low pile, but the fix is a verb and an antiforgery token. The
// callers post a form carrying one, the same way the Identity Server's own sign-out already did.
//
// The token has to be asked for. An endpoint that binds no form value is not given the antiforgery check by
// the framework, so the form carried a token nothing read and a POST from any site still signed people out.
app.MapPost("/account/logout", async (HttpContext context, PortalAccessTokenProvider tokens) =>
{
    if (context.User.FindFirst(PortalClaims.SessionId)?.Value is { Length: > 0 } sessionId)
        await tokens.RevokeAsync(sessionId, context.RequestAborted);

    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await context.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme);
}).RequireAuthorization().WithMetadata(new RequireAntiforgeryTokenAttribute());

app.Run();
