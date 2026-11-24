using System.Security.Claims;
using System.Text.Encodings.Web;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Validation.AspNetCore;

namespace Lembos.ServiceDefaults.Api.Auth;

public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Succeeds when the principal carries a matching <c>permission</c> claim.
/// </summary>
/// <remarks>
/// There is deliberately no administrator bypass. Administrator is a role whose permission set happens to be
/// every permission a person may hold (<c>BuiltInRoles.AdministratorPermissions</c>), so it satisfies this the
/// same way any other role does. With a bypass, the claim set would stop being the single answer to "what may this
/// principal do", and an audit of that answer would then be wrong.
/// </remarks>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (context.User.HasPermissionClaim(requirement.Permission))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Builds a permission policy on demand, so the permissions in the closed set do not each need a policy
/// registration that could fall out of step with it.
/// </summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        // Anything that is not one of ours falls through to whatever the host registered by that name.
        if (PermissionPolicy.PermissionFor(policyName) is not { } permission)
            return await base.GetPolicyAsync(policyName);

        // Parsed against the closed set, so a route asking for a permission that does not exist fails to
        // build a policy rather than building one nothing can satisfy — which would deny every caller and
        // look like a permissions problem rather than a typo.
        if (!Permission.IsValid(permission))
            return null;

        return new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(permission))
            .Build();
    }
}

public static class ClaimsPrincipalExtensions
{
    extension(ClaimsPrincipal principal)
    {
        public bool HasPermissionClaim(string permission) =>
            principal.HasClaim(LembosClaims.Permission, permission);

        public IReadOnlyCollection<Permission> GetPermissions() =>
        [
            .. principal.FindAll(LembosClaims.Permission)
                .Select(claim => Permission.TryParse(claim.Value, out var parsed) ? parsed : null)
                // A claim outside the closed set is dropped rather than throwing: a token issued before a
                // permission was removed must not make every request fail.
                .Where(parsed => parsed is not null)
                .Select(parsed => parsed!)
        ];

        public Guid? GetPrincipalId() =>
            Guid.TryParse(
                principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"),
                out var id)
                ? id
                : null;

        /// <summary>
        /// The service account acting on the subject's behalf, from the token's <c>act</c> claim (RFC 8693).
        /// </summary>
        /// <remarks>
        /// Provenance only. The authority on the token is already the intersection of the actor's and the
        /// subject's, computed by Identity at issue time, so nothing here needs to narrow it again.
        /// </remarks>
        public Guid? GetActorId()
        {
            var actor = principal.FindFirstValue(LembosClaims.Actor);
            if (string.IsNullOrEmpty(actor)) return null;

            try
            {
                return System.Text.Json.JsonDocument.Parse(actor).RootElement
                    .TryGetProperty("sub", out var subject) && Guid.TryParse(subject.GetString(), out var id)
                        ? id
                        : null;
            }
            catch (System.Text.Json.JsonException)
            {
                // RFC 8693 requires act to be a JSON object; anything else is not a token this issuer minted.
                return null;
            }
        }
    }
}

public static class AuthenticationExtensions
{
    /// <summary>How long a discovery or introspection call to Identity may take before it fails.</summary>
    public static readonly TimeSpan IdentityCallTimeout = TimeSpan.FromSeconds(10);

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Resource-server authentication: validate a token the Identity Server issued, then authorize on the
        /// permission claims it carries.
        /// </summary>
        /// <remarks>
        /// Authorization is registered <b>unconditionally</b>, because the routes depend on it: every endpoint
        /// requires a permission policy, and a policy provider that is absent makes the host fail to start
        /// rather than fail open. Only the <em>authentication</em> half is conditional.
        /// <para>
        /// Without an Identity section the API still starts, with a scheme that authenticates nobody. So every
        /// endpoint answers 401 until Identity is configured. That is deliberately not the same as running
        /// without authentication. If an API has a mode that skips the token check, every guardrail above that
        /// check is skipped too, and that mode is how an unauthenticated deployment happens.
        /// </para>
        /// </remarks>
        /// <param name="config">
        /// The bound section, or null when the service has none. Passed in rather than read here, because the
        /// caller binds and checks its whole configuration in one pass. A second bind in this method would be a
        /// second source of the same values, free to disagree with the first, and registered twice.
        /// </param>
        public IServiceCollection AddResourceServerAuthentication(ResourceServerConfig? config)
        {
            services.AddAuthorization();
            services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
            services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

            if (config is null)
            {
                services.AddAuthentication(NoIdentityConfiguredHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, NoIdentityConfiguredHandler>(
                        NoIdentityConfiguredHandler.SchemeName, displayName: null, configureOptions: null);

                return services;
            }

            services.AddOpenIddict()
                .AddValidation(options =>
                {
                    // Already a concrete origin: a service-discovery name is resolved when the service loads
                    // its configuration, because this is compared against the "iss" claim on every token and
                    // OpenIddict cannot be handed a name to resolve later.
                    options.SetIssuer(config.Url);
                    options.AddAudiences(config.Audience);

                    // Introspection rather than local validation: a token's permissions can be revoked when a
                    // role changes, and local signature validation would keep honouring a revoked token until
                    // it expired.
                    options.UseIntrospection()
                        .SetClientId(config.ClientId)
                        .SetClientSecret(config.ClientSecret);

                    // Discovery from inside the deployment where there is an address for it, which also moves
                    // introspection there: the document names its endpoints at the address it was fetched from.
                    if (!string.IsNullOrWhiteSpace(config.InternalUrl))
                    {
                        var discovery = new Uri(
                            new Uri(config.InternalUrl.TrimEnd('/') + "/"),
                            ".well-known/openid-configuration");

                        options.Configure(validation => validation.ConfigurationEndpoint = discovery);
                    }

                    // Reused for a short while rather than asked for on every request, which bounds what each
                    // API call costs Identity without giving up revocation — see IntrospectionCache.
                    options.AddEventHandler(IntrospectionCache.ReuseIntrospectedPrincipal.Descriptor);
                    options.AddEventHandler(IntrospectionCache.RememberIntrospectedPrincipal.Descriptor);

                    // Every authenticated request waits on these calls, so they fail within seconds (see ADR009).
                    options.UseSystemNetHttp()
                        .ConfigureHttpClient(client => client.Timeout = IdentityCallTimeout);
                    options.UseAspNetCore();
                });

            // Bounded, so a flood of distinct tokens cannot grow it without limit: one unit per entry, and the
            // cap is entries. A singleton because the cache is the point.
            services.AddMemoryCache();
            services.AddSingleton(new ResourceServerConfigHolder(config));
            services.AddSingleton<IntrospectionCache>(provider => new IntrospectionCache(
                new MemoryCache(new MemoryCacheOptions { SizeLimit = 10_000 }),
                provider.GetRequiredService<ResourceServerConfigHolder>().Config));

            services.AddAuthentication(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);

            return services;
        }
    }
}

/// <summary>The resource-server section, as the host bound it, for the cache's constructor.</summary>
/// <remarks>
/// A holder rather than registering <see cref="ResourceServerConfig"/> here: the host's loader already
/// registers the bound instance, and a second registration of the same type would be the two-sources
/// problem the loader exists to prevent.
/// </remarks>
internal sealed record ResourceServerConfigHolder(ResourceServerConfig Config);

/// <summary>
/// Authenticates nobody, for a host started without an Identity section.
/// </summary>
/// <remarks>
/// It exists so the API can run before Identity is deployed. Every endpoint answers 401, and the host does not
/// refuse to start. <c>NoResult</c> rather than <c>Fail</c>: both answer 401, but <c>Fail</c> would log every request as
/// a failed authentication, when nothing was wrong with the request: no Identity is configured to check it against.
/// </remarks>
internal sealed class NoIdentityConfiguredHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "NoIdentityConfigured";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.NoResult());
}
