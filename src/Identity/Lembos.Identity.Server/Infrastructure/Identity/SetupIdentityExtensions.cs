using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.ServiceDefaults.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using OpenIddict.Client;
using Quartz;

namespace Lembos.Identity.Server.Infrastructure.Identity;

internal static class SetupIdentityExtensions
{
    private const string CookieNamePrefix = ".Lembos.";
    private const string DataProtectionApplicationName = "Lembos.Identity";

    extension(IServiceCollection services)
    {
        public void AddAuthServices(IdentityServerConfig options)
        {
            // Data Protection secures the authentication cookies, the antiforgery tokens and Identity's own
            // reset/confirmation tokens. Left on the default file-based provider, the key ring lives inside
            // the container: it dies with the pod, signing everyone out on every restart, and no two replicas
            // ever agree on a key, so a cookie issued by one is rejected by the next. Both are fatal for an
            // identity provider, and both are silent — a rejected cookie just looks like a logged-out user.
            //
            // The key ring goes in the database rather than the cache. Keys are few, long-lived and must
            // survive: a Redis running any eviction policy may drop them under memory pressure, and the
            // symptom of that is every session ending at once with nothing logged to explain it. The database
            // is also what gets backed up.
            //
            // The application name is pinned because it salts key derivation: changing it invalidates every
            // payload protected under the old name.
            //
            // Encrypted at rest when a certificate is supplied. Persisting the ring to the database is what
            // makes that necessary: the rows protect every cookie and antiforgery token this server issues,
            // and unencrypted they turn read access on one table into the ability to forge any of them. The
            // framework announces the gap at startup — "No XML encryptor configured" — and proceeds anyway.
            //
            // UnprotectKeysWithAnyCertificate names the same certificate so that turning this on is not a
            // flag day: keys written before it stay readable in plaintext, keys written after are encrypted,
            // and nobody is signed out by the change.
            var dataProtection = services.AddDataProtection()
                .SetApplicationName(DataProtectionApplicationName)
                .PersistKeysToDbContext<ApplicationDbContext>();

            if (options.DataProtection.HasKeyProtectionCertificate)
            {
                var keyProtection = options.DataProtection.GetKeyProtectionCertificate();

                dataProtection
                    .ProtectKeysWithCertificate(keyProtection)
                    .UnprotectKeysWithAnyCertificate(keyProtection);
            }

            services.AddAntiforgery(opt =>
            {
                opt.Cookie.Name = CookieNamePrefix + "Identity.Antiforgery";
            });

            // The permission handler the admin endpoints' policies depend on. Registered here rather than
            // through AddResourceServerAuthentication, which would also make the bearer scheme this host's
            // default and break every Blazor page that expects the cookie.
            services.AddAuthorization();
            services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

            services.AddCascadingAuthenticationState();
            services.AddScoped<IClaimsTransformation, IdentityClaimsTransformation>();
            services.AddScoped<AuthenticationStateProvider, RevalidatingAuthStateProvider>();

            services.AddAuthentication(opt =>
                {
                    opt.DefaultScheme = IdentityConstants.ApplicationScheme;
                    opt.DefaultSignInScheme = IdentityConstants.ExternalScheme;
                })
                .AddIdentityCookies(opt =>
                {
                    opt.ApplicationCookie?.Configure(cfg =>
                    {
                        cfg.Cookie.Name = CookieNamePrefix + IdentityConstants.ApplicationScheme;
                        cfg.LoginPath = new PathString("/account/login");
                        cfg.AccessDeniedPath = new PathString("/account/access-denied");

                        // Honoured only while its browser session is live (BrowserSessions), after the framework's
                        // own security-stamp check: a browser signed out from the account page, or one from before
                        // sessions were recorded, is signed out here at its next request.
                        cfg.Events.OnValidatePrincipal = async context =>
                        {
                            await SecurityStampValidator.ValidatePrincipalAsync(context);
                            if (context.Principal is null)
                                return;

                            var sessions = context.HttpContext.RequestServices.GetRequiredService<BrowserSessions>();
                            if (await sessions.AcceptAsync(ServiceAccountSignInManager.SessionId(context.Principal)))
                                return;

                            context.RejectPrincipal();
                            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                        };
                    });
                    opt.ExternalCookie?.Configure(cfg =>
                    {
                        cfg.Cookie.Name = CookieNamePrefix + IdentityConstants.ExternalScheme;
                    });
                    // "Remember this browser": absolute, not sliding. The framework renews a sliding cookie
                    // whenever it is read past half its life, and it is read at every sign-in — so a browser
                    // used once a week would be spared the code for ever. See SecondFactorConfig.
                    opt.TwoFactorRememberMeCookie?.Configure(cfg =>
                    {
                        cfg.Cookie.Name = CookieNamePrefix + IdentityConstants.TwoFactorRememberMeScheme;
                        cfg.ExpireTimeSpan = options.Identity.Login.SecondFactor.RememberBrowserFor;
                        cfg.SlidingExpiration = false;
                    });
                    opt.TwoFactorUserIdCookie?.Configure(cfg =>
                    {
                        cfg.Cookie.Name = CookieNamePrefix + IdentityConstants.TwoFactorUserIdScheme;
                    });
                });
        }

        public void AddIdentityServices(IdentityServerConfig options, bool isDevelopment)
        {
            services.Configure<IdentityOptions>(opt =>
            {
                // Configure Identity to use the same JWT claims as OpenIddict instead
                // of the legacy WS-Federation claims it uses by default (ClaimTypes),
                // to eliminate the need for the mapping in the authorization controller.
                opt.ClaimsIdentity.UserNameClaimType = OpenIddictConstants.Claims.Name;
                opt.ClaimsIdentity.UserIdClaimType = OpenIddictConstants.Claims.Subject;
                opt.ClaimsIdentity.RoleClaimType = OpenIddictConstants.Claims.Role;
                opt.ClaimsIdentity.EmailClaimType = OpenIddictConstants.Claims.Email;
            });

            services.AddIdentityCore<ApplicationUser>(opt =>
                {
                    opt.User.AllowedUserNameCharacters = options.Identity.Login.User.AllowedUserNameCharacters;
                    opt.User.RequireUniqueEmail = options.Identity.Login.User.RequireUniqueEmail;

                    opt.Password.RequiredLength = options.Identity.Login.Password.RequiredLength;
                    opt.Password.RequiredUniqueChars = options.Identity.Login.Password.RequiredUniqueChars;
                    opt.Password.RequireNonAlphanumeric = options.Identity.Login.Password.RequireNonAlphanumeric;
                    opt.Password.RequireLowercase = options.Identity.Login.Password.RequireLowercase;
                    opt.Password.RequireUppercase = options.Identity.Login.Password.RequireUppercase;
                    opt.Password.RequireDigit = options.Identity.Login.Password.RequireDigit;

                    // Lockout is the only thing standing between a password and an offline-speed guessing
                    // run against the login form and the token endpoint. The framework defaults (5 attempts,
                    // 5 minutes) are sane; the configuration exists to lengthen them, not to switch them off.
                    opt.Lockout.AllowedForNewUsers = options.Identity.Login.Lockout.AllowedForNewUsers;
                    opt.Lockout.MaxFailedAccessAttempts = options.Identity.Login.Lockout.MaxFailedAccessAttempts;
                    opt.Lockout.DefaultLockoutTimeSpan = options.Identity.Login.Lockout.DefaultLockoutTimeSpan;

                    opt.SignIn.RequireConfirmedAccount = true;

                    // Shared with the design-time factory, so the schema the migrations describe and the
                    // schema the host maps cannot drift apart.
                    opt.Stores.SchemaVersion = ApplicationDbContext.IdentitySchemaVersion;
                })
                .AddRoles<IdentityRole<Guid>>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                // The two guards that have to hold however the caller arrived. Both are overrides on the
                // type every path already funnels through, rather than checks at each call site — a page or
                // an endpoint added later inherits them instead of having to remember them.
                //
                // Unlinking the directory's login, and holding a local password, are refused for accounts a
                // directory owns; signing in at all is refused for machines.
                .AddUserManager<DirectorySourcedUserManager>()
                .AddSignInManager<ServiceAccountSignInManager>()
                .AddDefaultTokenProviders();

            // Owed to the Worker, which sends what the platform mails through its one relay; this server holds none.
            services.AddScoped<AccountMail>();
            services.AddScoped<IEmailSender<ApplicationUser>>(provider => provider.GetRequiredService<AccountMail>());

            services.AddScoped<ExternalEmailVerificationService>();

            // Asked with the person's own token at sign-in; brief, because the person is waiting on it.
            services.AddScoped<DirectoryMembership>();
            services.AddHttpClient(DirectoryMembership.GitHubClientName, client =>
            {
                client.BaseAddress = new Uri("https://api.github.com/");
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Lembos-Identity");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            });

            // The administrator rule, settled once from the setting or, when it is unset, the environment.
            services.AddSingleton(new AdministratorSecondFactor(
                options.Identity.Login.SecondFactor.RequiredForAdministrators ?? !isDevelopment));
            services.AddScoped<AuthenticatorEnrolment>();
            services.AddScoped<SignedInSessions>();
            services.AddScoped<BrowserSessions>();
            services.AddMemoryCache();

            // The re-check against the security stamp rebuilds the session's principal from the account; without
            // this it would drop when the person signed in, and with it the cut-off a signed-out application holds.
            services.Configure<SecurityStampValidatorOptions>(opt =>
                opt.OnRefreshingPrincipal = ServiceAccountSignInManager.KeepSessionClaims);

            // Who a person has authorised to act for them. Scoped, over OpenIddict's own managers, so a grant
            // recorded by the consent screen and one recorded through the management surface are the same row.
            services.AddScoped<DelegationGrants>();

            // What a principal's roles confer, read once per token and once per introspection.
            services.AddScoped<PrincipalAuthority>();

            services.AddSingleton<ServiceOriginResolver>();

            // Where an invitation link points. Its own resolver rather than the one above, because this is
            // the server's own address and not another service's — and the internal listener it must exclude is
            // a fact only this process holds.
            //
            // Constructed by hand because IdentityServerConfig is not in the container: this service binds
            // its whole configuration into one validated root at startup and passes it down, so a type that
            // asked DI for it would compile, register, and then fail the container's own validation at
            // Build() — which is where it did fail.
            services.AddSingleton(provider => new PublicOriginResolver(
                provider.GetRequiredService<IServer>(),
                options,
                provider.GetRequiredService<ILogger<PublicOriginResolver>>()));
            services.AddScoped<OpenIdConnectSeeder>();
        }

        public void AddOpenIdConnectServices(IdentityServerConfig options, bool isDevelopment)
        {
            // OpenIddict offers native integration with Quartz.NET to perform scheduled tasks
            // (like pruning orphaned authorizations/tokens from the database) at regular intervals.
            services.AddQuartz(opt =>
            {
                opt.UseSimpleTypeLoader();
                opt.UseInMemoryStore();
            });

            // Register the Quartz.NET service and configure it to block shutdown until jobs are complete.
            services.AddQuartzHostedService(opt => opt.WaitForJobsToComplete = true);

            services.AddOpenIddict()
                // Register the OpenIddict core components.
                .AddCore(opt =>
                {
                    // Configure OpenIddict to use the Entity Framework Core stores and models.
                    // Note: call ReplaceDefaultEntities() to replace the default OpenIddict entities.
                    opt.UseEntityFrameworkCore()
                        .UseDbContext<ApplicationDbContext>();

                    // Enable Quartz.NET integration.
                    opt.UseQuartz();
                })
                // Register the OpenIddict server components.
                .AddServer(opt =>
                {
                    // Enable the authorization, logout, token, userinfo and introspection endpoints.
                    opt.SetAuthorizationEndpointUris("/connect/authorize")
                        .SetDeviceAuthorizationEndpointUris("/connect/device")
                        .SetEndSessionEndpointUris("/connect/logout", "/connect/endsession")
                        .SetEndUserVerificationEndpointUris("/connect/verify")
                        .SetIntrospectionEndpointUris("/connect/introspect")
                        .SetRevocationEndpointUris("/connect/revoke")
                        .SetTokenEndpointUris("/connect/token")
                        .SetUserInfoEndpointUris("/connect/userinfo");

                    // Enable default flows.
                    //
                    // Implicit is deliberately absent: it returns tokens in the URL fragment, where they land
                    // in history and referrers, and OAuth 2.1 drops it. Code+PKCE is its replacement.
                    //
                    // PKCE is required per client rather than server-wide: the seeder writes the requirement
                    // into every registration unless it opts out, and only a confidential client may (see
                    // IdentityServerConfigValidator). Temporal's web UI is that client — it sends no code
                    // challenge, and redeems the code with a secret instead.
                    // Pinned so every listener agrees on who issued a token. The management surface binds a
                    // second port, and without this a token minted on the public one is refused there as having
                    // an invalid issuer.
                    if (!string.IsNullOrWhiteSpace(options.OpenIdConnect.Issuer))
                        opt.SetIssuer(options.OpenIdConnect.Issuer);

                    opt.AllowAuthorizationCodeFlow()
                        .AllowDeviceAuthorizationFlow()
                        .AllowClientCredentialsFlow()
                        .AllowRefreshTokenFlow()
                        .AllowTokenExchangeFlow();

                    // The resource owner password grant hands the user's password to the client, which rules
                    // out federation, passkeys and any second factor, and makes the token endpoint a password
                    // oracle. RFC 9700 advises against it and OAuth 2.1 removes it. Off unless a deployment
                    // knowingly turns it on for a first-party client that has no other option.
                    if (options.Identity.Login.AllowPasswordGrant)
                    {
                        opt.AllowPasswordFlow();
                    }

                    // The APIs a client may name as the resource its token is for (RFC 8707). Only a client whose origin
                    // this deployment states has one, and OpenIddict refuses a resource it was not told of.
                    foreach (var application in options.OpenIdConnect.Applications.Values)
                    {
                        if (application is { BaseUrl: { Length: > 0 } origin, ResourcePath: { Length: > 0 } path })
                            opt.RegisterResources(new Uri(new Uri(origin), path));
                    }

                    opt.RegisterScopes(
                        OpenIddictConstants.Scopes.OpenId,
                        OpenIddictConstants.Scopes.Email,
                        OpenIddictConstants.Scopes.Profile,
                        OpenIddictConstants.Scopes.Roles,
                        "platform",
                        "mcp");

                    // Register the signing and encryption credentials.
                    if (isDevelopment
                        && options.OpenIdConnect.EncryptionKeyBase64 is null
                        && !options.OpenIdConnect.HasSigningKey)
                    {
                        // Ephemeral rather than development certificates: the certificate variants put the
                        // private key in the OS certificate store, and on macOS every signing operation then
                        // needs keychain access, which fails with OSStatus -128 whenever nobody is present to
                        // approve the prompt. Ephemeral keys live in memory, so a restart invalidates the
                        // tokens it issued — acceptable locally, and the reason this branch is development
                        // only.
                        opt.AddEphemeralEncryptionKey()
                            .AddEphemeralSigningKey();
                    }
                    else
                    {
                        // Register the symmetric encryption and signing key credentials.
                        opt.AddEncryptionKey(options.OpenIdConnect.GetEncryptionKey());
                        opt.AddSigningCredentials(options.OpenIdConnect.GetSigningCredentials());
                    }

                    opt.DisableAccessTokenEncryption();

                    // Register the ASP.NET Core host and configure the ASP.NET Core-specific options.
                    opt.UseAspNetCore()
                        .EnableStatusCodePagesIntegration()
                        .EnableAuthorizationEndpointPassthrough()
                        .EnableEndSessionEndpointPassthrough()
                        .EnableEndUserVerificationEndpointPassthrough()
                        .EnableTokenEndpointPassthrough()
                        .EnableUserInfoEndpointPassthrough();

                    opt.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(5))
                        .SetAccessTokenLifetime(TimeSpan.FromMinutes(5))
                        .SetIdentityTokenLifetime(TimeSpan.FromMinutes(20))
                        .SetRefreshTokenLifetime(TimeSpan.FromDays(14));

                    // Enrich introspection responses with permission claims.
                    opt.AddEventHandler(IntrospectClaimsEnricherHandler.Descriptor);
                })
                .AddClient(opt =>
                {
                    // Register the ASP.NET Core host and configure the ASP.NET Core-specific options.
                    opt.UseAspNetCore()
                        .EnableStatusCodePagesIntegration()
                        .EnableRedirectionEndpointPassthrough();

                    // Flows that need no redirection endpoint.
                    //
                    // The password grant is gated on the same setting as the server half rather than being
                    // "safe to enable unconditionally" as this comment used to claim. It is the same grant with
                    // the same property — a client that handles the user's password — and a deployment that
                    // has deliberately refused it on one side has not agreed to it on the other.
                    opt.AllowClientCredentialsFlow()
                        .AllowRefreshTokenFlow();

                    if (options.Identity.Login.AllowPasswordGrant)
                    {
                        opt.AllowPasswordFlow();
                    }

                    if (isDevelopment
                        && options.OpenIdConnect.EncryptionKeyBase64 is null
                        && !options.OpenIdConnect.HasSigningKey)
                    {
                        // See the server registration above for why these are ephemeral, not certificates.
                        opt.AddEphemeralEncryptionKey()
                            .AddEphemeralSigningKey();
                    }
                    else
                    {
                        // Register the symmetric encryption and signing key credentials.
                        opt.AddEncryptionKey(options.OpenIdConnect.GetEncryptionKey());
                        opt.AddSigningCredentials(options.OpenIdConnect.GetSigningCredentials());
                    }

                    // Register the System.Net.Http integration and use the identity of the current
                    // assembly as a more specific user agent, which can be useful when dealing with
                    // providers that use the user agent as a way to throttle requests (e.g Reddit).
                    opt.UseSystemNetHttp()
                        .SetProductInformation(typeof(Program).Assembly);

                    // Register the Web providers integrations.
                    //
                    // Note: to mitigate mix-up attacks, it's recommended to use a unique redirection endpoint
                    // URI per provider, unless all the registered providers support returning a special "iss"
                    // parameter containing their URL as part of authorization responses. For more information,
                    // see https://datatracker.ietf.org/doc/html/draft-ietf-oauth-security-topics#section-4.4.

                    var providers = options.Identity.ExternalProviders.Where(entry => entry.Value.Enabled).ToList();
                    if (providers.Count is 0)
                    {
                        return;
                    }

                    foreach (var (name, provider) in providers)
                    {
                        // A redirect URI of its own per provider, for the mix-up reason above.
                        var redirectUri = $"connect/callback/login/{name.ToLowerInvariant()}";

                        // GitHub through its web provider, because it speaks only OAuth: there is no issuer to discover.
                        if (!provider.IsOpenIdConnect)
                        {
                            opt.UseWebProviders().AddGitHub(opts =>
                            {
                                opts.SetClientId(provider.ClientId!)
                                    .SetClientSecret(provider.ClientSecret!)
                                    .SetRedirectUri(redirectUri)
                                    .SetProviderName(name)
                                    .SetProviderDisplayName(provider.ResolvedDisplayName(name));

                                if (provider.Scopes.Count > 0)
                                    opts.AddScopes([.. provider.Scopes]);

                                // What lets a sign-in say whether the person still belongs to the directory's
                                // organisations (ADR010). Asked of everyone signing in through it, which GitHub shows.
                                if (options.Identity.Directory.Reads(name))
                                    opts.AddScopes("read:org");
                            });

                            continue;
                        }

                        var registration = new OpenIddictClientRegistration
                        {
                            RegistrationId = $"signin:{name}",
                            ProviderName = name,
                            ProviderDisplayName = provider.ResolvedDisplayName(name),
                            Issuer = provider.ResolvedIssuer,
                            ClientId = provider.ClientId,
                            ClientSecret = provider.ClientSecret,
                            RedirectUri = new Uri(redirectUri, UriKind.Relative)
                        };

                        registration.Scopes.UnionWith([
                            OpenIddictConstants.Scopes.OpenId,
                            OpenIddictConstants.Scopes.Profile,
                            OpenIddictConstants.Scopes.Email,
                            .. provider.Scopes
                        ]);

                        opt.AddRegistration(registration);
                    }

                    // Enable flows that require redirection endpoints (only when providers are registered).
                    // Code flow only — this is the client half, talking out to the external providers, and all of
                    // them support it. Implicit would only widen what an external provider may hand back.
                    opt.AllowAuthorizationCodeFlow();
                })
                // Register the OpenIddict validation components.
                .AddValidation(opt =>
                {
                    // Import the configuration from the local OpenIddict server instance.
                    //
                    // Local, not introspection: this server issued the token, so it can validate it against
                    // its own keys without a network hop — and introspecting itself would need a client
                    // registration for itself, which is a circularity with no benefit.
                    opt.UseLocalServer();

                    // Identity is a resource server for its own management API. Without this audience a
                    // token issued for the platform scope would be rejected here, and the admin endpoints
                    // would be unreachable by anything.
                    opt.AddAudiences("identity");

                    // Register the System.Net.Http integration.
                    opt.UseSystemNetHttp();
                    // Register the ASP.NET Core host.
                    opt.UseAspNetCore();
                });

            services.AddSession(opt =>
            {
                opt.IdleTimeout = TimeSpan.FromHours(2);
                opt.Cookie.Name = CookieNamePrefix + "Identity.Session";
                opt.Cookie.HttpOnly = true;
                // Lax, not None. This session carries the authorization endpoint's re-authentication state,
                // and nothing embeds this server cross-site — the flows that leave and return do so by
                // top-level redirect, which Lax still sends.
                opt.Cookie.SameSite = SameSiteMode.Lax;
                opt.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                opt.Cookie.IsEssential = true;
            });
        }

        /// <summary>
        /// Places the CORS middleware ahead of OpenIddict's, which would otherwise answer browser preflights
        /// on the /connect endpoints itself. See <see cref="CorsPreflightStartupFilter"/>.
        /// </summary>
        public void AddCorsPreflightHandler()
        {
            services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, CorsPreflightStartupFilter>());
        }
    }
}
