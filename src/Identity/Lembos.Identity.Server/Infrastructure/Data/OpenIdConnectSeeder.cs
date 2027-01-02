using System.Globalization;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>Reconciles the registered OAuth applications and scopes with what configuration declares.</summary>
/// <remarks>
/// Reconciled rather than created only when absent. Otherwise a redirect URI that changed would leave the stored
/// registration on the old origin, and the user would meet "invalid redirect_uri" at the end of a sign-in.
/// </remarks>
internal sealed class OpenIdConnectSeeder(
    IOpenIddictApplicationManager applicationManager,
    IOpenIddictScopeManager scopeManager,
    UserManager<ApplicationUser> userManager,
    ServiceOriginResolver originResolver,
    ILogger<OpenIdConnectSeeder> logger)
{
    public async Task SeedAsync(IdentityServerConfig options, CorsOptions corsOptions, CancellationToken cancellationToken)
    {
        foreach (var (name, scope) in options.OpenIdConnect.Scopes)
        {
            await ReconcileScopeAsync(name, scope, cancellationToken);
        }

        // Interactive clients, which are genuinely per-deployment: where they are reachable, and which
        // redirect paths the exchange may return to. Service accounts are excluded because Core declares
        // them — a settings entry for one carries a public key and nothing else.
        foreach (var (clientId, application) in options.OpenIdConnect.Applications)
        {
            if (BuiltInServiceAccounts.ForClient(clientId) is not null)
                continue;

            // Not deployed here. Left alone rather than registered against no origin; if it was registered
            // before, the undeclared-client warning below names it.
            if (application is { Optional: true, HasOrigin: false })
                continue;

            await ReconcileApplicationAsync(clientId, application, corsOptions, cancellationToken);
        }

        // The machine clients, derived rather than configured. Only the public key is a deployment concern,
        // so it is the one field read from settings; the grants, scope and display name follow from the
        // declaration the Orchestrator seeds its principal from, which is what stops the two services
        // describing the same account differently.
        foreach (var declared in BuiltInServiceAccounts.All)
        {
            options.OpenIdConnect.Applications.TryGetValue(declared.ClientId, out var configured);

            await ReconcileApplicationAsync(
                declared.ClientId, ApplicationFor(declared, configured), corsOptions, cancellationToken);
        }

        await WarnAboutUndeclaredApplicationsAsync(options, cancellationToken);
    }

    /// <summary>Reports registered clients that configuration no longer declares.</summary>
    /// <remarks>
    /// This seeder never deletes, so a client removed from configuration stays registered and usable until somebody
    /// retires it. Pruning on absence would turn every configuration that failed to load into revoked credentials: an
    /// outage, seen as <c>invalid_client</c> on every caller at once.
    /// </remarks>
    private async Task WarnAboutUndeclaredApplicationsAsync(
        IdentityServerConfig options,
        CancellationToken cancellationToken)
    {
        var registered = new List<string>();

        await foreach (var application in applicationManager.ListAsync(cancellationToken: cancellationToken))
        {
            if (await applicationManager.GetClientIdAsync(application, cancellationToken) is { } clientId)
                registered.Add(clientId);
        }

        // A team's machine is declared by the Orchestrator, which registered its client through the admin
        // surface; the account it authenticates as is the record of that.
        var owned = userManager.Users
            .Where(user => user.Type == AccountType.Service && user.ClientId != null)
            .Select(user => user.ClientId!)
            .ToList();

        foreach (var clientId in Undeclared(registered, options, owned))
        {
            logger.LogWarning(
                "The OAuth client '{ClientId}' is registered but no longer declared. It keeps its secret and "
                + "its redirect URIs and can still obtain tokens; nothing here removes it. Delete it "
                + "deliberately if it is retired, or restore its declaration if this is a configuration "
                + "mistake.", clientId);
        }
    }

    /// <summary>Which registered client ids nothing declares any more.</summary>
    /// <remarks>
    /// Declared means a deployed entry in configuration, an entry in <see cref="BuiltInServiceAccounts"/>, or a service
    /// account the Orchestrator created at runtime (<paramref name="owned"/>). The platform's machine clients are
    /// derived, and a team's are registered by the identity sync, so neither may look retired on every start.
    /// </remarks>
    internal static IReadOnlyList<string> Undeclared(
        IEnumerable<string> registered,
        IdentityServerConfig options,
        IEnumerable<string>? owned = null)
    {
        // An optional client with no origin is one this deployment does not run, so a registration left over
        // from when it did is as retired as one whose declaration was deleted.
        var declared = new HashSet<string>(
            options.OpenIdConnect.Applications
                .Where(application => application.Value is not { Optional: true, HasOrigin: false })
                .Select(application => application.Key),
            StringComparer.Ordinal);

        foreach (var account in BuiltInServiceAccounts.All)
            declared.Add(account.ClientId);

        foreach (var clientId in owned ?? [])
            declared.Add(clientId);

        return [.. registered.Where(clientId => !declared.Contains(clientId))];
    }

    /// <summary>The OAuth client a declared service account authenticates as.</summary>
    /// <remarks>
    /// <c>native</c> and confidential: it holds a key and has no browser, so there is no redirect URI and no consent
    /// screen. Only the public key comes from configuration. An account that requires delegation also gets the
    /// token-exchange grant.
    /// </remarks>
    internal static OpenIdConnectApplicationConfig ApplicationFor(
        BuiltInServiceAccount declared,
        OpenIdConnectApplicationConfig? configured) => new()
        {
            DisplayName = declared.Name,
            ApplicationType = OpenIddictConstants.ApplicationTypes.Native,
            PublicKey = configured?.PublicKey,
            Scopes = ["platform"],
            GrantTypes = declared.RequiresDelegation
            ?
            [
                OpenIddictConstants.GrantTypes.ClientCredentials,
                OpenIddictConstants.GrantTypes.TokenExchange
            ]
            : [OpenIddictConstants.GrantTypes.ClientCredentials]
        };

    private async Task ReconcileScopeAsync(
        string name,
        OpenIdConnectScopeConfig options,
        CancellationToken cancellationToken)
    {
        var descriptor = new OpenIddictScopeDescriptor { Name = name, DisplayName = options.DisplayName ?? name };

        foreach (var resource in options.Resources)
        {
            descriptor.Resources.Add(resource);
        }

        var existing = await scopeManager.FindByNameAsync(name, cancellationToken);
        if (existing is null)
        {
            await scopeManager.CreateAsync(descriptor, cancellationToken);
            logger.LogInformation("Registered scope {Scope}.", name);
            return;
        }

        await scopeManager.UpdateAsync(existing, descriptor, cancellationToken);
    }

    private async Task ReconcileApplicationAsync(
        string clientId,
        OpenIdConnectApplicationConfig options,
        CorsOptions corsOptions,
        CancellationToken cancellationToken)
    {
        var origins = ResolveOrigins(clientId, options);

        // A client whose origin cannot be resolved is skipped rather than registered against a guessed host:
        // a wrong redirect URI is worse than a missing registration, because it is a URI an attacker could
        // come to control while the registration keeps saying it is trusted.
        if (origins.Count is 0 && options.RedirectPaths.Count > 0)
        {
            logger.LogError(
                "Skipping client {ClientId}: no origin could be resolved and it declares redirect paths.",
                clientId);
            return;
        }

        var descriptor = BuildDescriptor(clientId, options, origins);

        var existing = await applicationManager.FindByClientIdAsync(clientId, cancellationToken);
        if (existing is null)
        {
            await applicationManager.CreateAsync(descriptor, cancellationToken);
            logger.LogInformation("Registered client {ClientId} at {Origins}.", clientId, origins);
        }
        else
        {
            await applicationManager.UpdateAsync(existing, descriptor, cancellationToken);
            logger.LogInformation("Updated client {ClientId} at {Origins}.", clientId, origins);
        }

        // The browser-facing clients call this server cross-origin (the token exchange, and the userinfo
        // endpoint), so their origins have to be allowed. Derived from the registration rather than
        // configured twice, which is how the two drift.
        foreach (var origin in origins)
        {
            AllowOrigin(corsOptions, origin);
        }

        // Looked up rather than configured. A client is a service account because Core says it is one, so
        // an operator cannot turn an interactive client into a machine by adding a settings block, and the
        // account's name, description, roles and delegation rule cannot differ from the ones the Orchestrator
        // seeds its principal with.
        if (BuiltInServiceAccounts.ForClient(clientId) is { } declared)
        {
            await ReconcileServiceAccountAsync(declared);
        }
    }

    /// <summary>Creates or updates the account an OAuth client authenticates as.</summary>
    /// <remarks>
    /// Created with no password, no email and no confirmation, so the framework's <c>SignIn.RequireConfirmedAccount</c>
    /// check refuses it even on a sign-in path nobody thought to guard. The explicit refusals are in
    /// <see cref="Identity.ServiceAccountSignInManager"/> and on the password pages.
    /// </remarks>
    private async Task ReconcileServiceAccountAsync(BuiltInServiceAccount declared)
    {
        var clientId = declared.ClientId;
        var displayName = declared.Name;

        // By client id, not by name: the name is a label, the client id is the link. Renaming an account
        // must not orphan it and silently create a second one alongside.
        var account = userManager.Users.SingleOrDefault(user => user.ClientId == clientId);

        if (account is null)
        {
            account = new ApplicationUser
            {
                // The reserved id when there is one, so the Orchestrator can seed a matching principal —
                // its ActorId is a foreign key, and a generated id here means every write by this account
                // fails on the constraint. A client with no reserved id gets a generated one and simply
                // cannot author anything in the Orchestrator until it is given one.
                Id = BuiltInServiceAccounts.ForClient(clientId)?.Id ?? Guid.CreateVersion7(),
                // Prefixed, and never an address: FindByNameAsync on the password grant and
                // FindByEmailAsync on the reset pages must not be able to reach a service account.
                UserName = $"svc-{clientId}",
                DisplayName = displayName,
                Email = null,
                EmailConfirmed = false,
                Status = UserStatus.Active,
                Type = AccountType.Service,
                ClientId = clientId,
                RequiresDelegation = declared.RequiresDelegation
            };

            var created = await userManager.CreateAsync(account);
            if (!created.Succeeded)
            {
                logger.LogError("Could not create the service account for client {ClientId}: {Errors}",
                    clientId, string.Join("; ", created.Errors.Select(error => error.Description)));
                return;
            }

            logger.LogInformation("Created service account {AccountId} for client {ClientId}.",
                account.Id, clientId);
        }
        else
        {
            account.DisplayName = displayName;
            account.Type = AccountType.Service;
            account.RequiresDelegation = declared.RequiresDelegation;

            await userManager.UpdateAsync(account);
        }

        // Reconciled, not merely added: a role dropped from configuration has to come off the account, or
        // revoking a machine's authority would mean editing the database by hand.
        var current = await userManager.GetRolesAsync(account);

        var toRemove = current.Except(declared.Roles, StringComparer.OrdinalIgnoreCase).ToList();
        var toAdd = declared.Roles.Except(current, StringComparer.OrdinalIgnoreCase).ToList();

        if (toRemove.Count > 0)
        {
            await userManager.RemoveFromRolesAsync(account, toRemove);
            logger.LogInformation("Removed roles {Roles} from service account {ClientId}.", toRemove, clientId);
        }

        if (toAdd.Count > 0)
        {
            await userManager.AddToRolesAsync(account, toAdd);
            logger.LogInformation("Granted roles {Roles} to service account {ClientId}.", toAdd, clientId);
        }
    }

    private List<Uri> ResolveOrigins(string clientId, OpenIdConnectApplicationConfig options)
    {
        var origins = new List<Uri>();

        if (!string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            Add(options.BaseUrl);
        }
        else if (!string.IsNullOrWhiteSpace(options.ServiceName))
        {
            var resolved = originResolver.Resolve(options.ServiceName);
            if (resolved is null)
            {
                logger.LogWarning("Client {ClientId} names service {Service}, which did not resolve.",
                    clientId, options.ServiceName);
            }
            else
            {
                origins.Add(resolved);
            }
        }

        return origins;

        void Add(string value)
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var absolute))
            {
                var origin = new Uri(absolute.GetLeftPart(UriPartial.Authority));
                if (!origins.Contains(origin))
                {
                    origins.Add(origin);
                }
            }
            else
            {
                logger.LogWarning("Client {ClientId} declares origin {Origin}, which is not an absolute URI.",
                    clientId, value);
            }
        }
    }

    internal static OpenIddictApplicationDescriptor BuildDescriptor(
        string clientId,
        OpenIdConnectApplicationConfig options,
        List<Uri> origins)
    {
        var hasSecret = !string.IsNullOrWhiteSpace(options.Secret);
        var hasKey = !string.IsNullOrWhiteSpace(options.PublicKey);

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = options.DisplayName ?? clientId,
            ApplicationType = options.ApplicationType,
            ConsentType = options.ConsentType,
            // A client with no credential is public by definition — a browser app cannot keep one — and
            // saying so makes OpenIddict refuse the client-authenticated grants rather than silently
            // allowing them. A key is a credential too: the client proves itself with assertions this
            // server verifies against the public half registered here, and holds no secret at all.
            ClientType = hasSecret || hasKey
                ? OpenIddictConstants.ClientTypes.Confidential
                : OpenIddictConstants.ClientTypes.Public,
            ClientSecret = hasSecret ? options.Secret : null,
            JsonWebKeySet = hasKey ? ClientKeySets.Of(options.PublicKey!) : null
        };

        foreach (var uri in BuildUris(origins, options.RedirectPaths))
        {
            descriptor.RedirectUris.Add(uri);
        }

        foreach (var uri in options.AllRedirectUris)
        {
            descriptor.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
        }

        foreach (var uri in BuildUris(origins, options.PostLogoutRedirectPaths))
        {
            descriptor.PostLogoutRedirectUris.Add(uri);
        }

        ApplyPermissions(descriptor, options);

        if (options.ResourcePath is { Length: > 0 } resourcePath)
        {
            foreach (var resource in BuildUris(origins, [resourcePath]))
            {
                descriptor.Permissions.Add(
                    OpenIddictConstants.Permissions.Prefixes.Resource + resource.AbsoluteUri);
            }
        }

        if (options.RequireProofKeyForCodeExchange &&
            options.GrantTypes.Contains(OpenIddictConstants.GrantTypes.AuthorizationCode))
        {
            descriptor.Requirements.Add(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);
        }

        // OpenIddict reads a client's own lifetime from its settings ahead of the server-wide one, in the
        // invariant TimeSpan form.
        if (options.RefreshTokenLifetime is { } refreshTokenLifetime)
        {
            descriptor.Settings[OpenIddictConstants.Settings.TokenLifetimes.RefreshToken] =
                refreshTokenLifetime.ToString("c", CultureInfo.InvariantCulture);
        }

        return descriptor;
    }

    private static IEnumerable<Uri> BuildUris(List<Uri> origins, List<string> paths)
    {
        foreach (var origin in origins)
        {
            foreach (var path in paths)
            {
                // Relative combine, so a path is written once in configuration and stays correct when the
                // origin changes. "/" yields the origin itself, which a SPA registered at its root needs.
                if (Uri.TryCreate(origin, path, out var absolute))
                {
                    yield return absolute;
                }
            }
        }
    }

    private static void ApplyPermissions(
        OpenIddictApplicationDescriptor descriptor,
        OpenIdConnectApplicationConfig options)
    {
        foreach (var grant in options.GrantTypes)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.GrantType + grant);

            // Endpoint and response-type permissions follow from the grant, so configuration states the
            // intent once. Listing them separately is how a client ends up allowed a grant it cannot reach.
            switch (grant)
            {
                case OpenIddictConstants.GrantTypes.AuthorizationCode:
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Authorization);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.EndSession);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.ResponseTypes.Code);
                    break;

                case OpenIddictConstants.GrantTypes.RefreshToken:
                case OpenIddictConstants.GrantTypes.ClientCredentials:
                case OpenIddictConstants.GrantTypes.Password:
                // Token exchange reaches the token endpoint like the rest. Its absence here meant the grant
                // permission was granted while the endpoint permission was not, so a request was rejected
                // before it ever reached the branch that implements it.
                case OpenIddictConstants.GrantTypes.TokenExchange:
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
                    break;

                case OpenIddictConstants.GrantTypes.DeviceCode:
                    // No permission exists for the end-user verification endpoint: it is reached with a user
                    // code rather than with client credentials, so there is no client to authorize there.
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.DeviceAuthorization);
                    descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
                    break;
            }
        }

        if (options.AllowIntrospection)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Introspection);
        }

        foreach (var scope in options.Scopes)
        {
            // openid is a marker on the request rather than a grantable scope, and OpenIddict rejects a
            // permission for it.
            if (scope is OpenIddictConstants.Scopes.OpenId)
            {
                continue;
            }

            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + scope);
        }
    }

    private static void AllowOrigin(CorsOptions corsOptions, Uri origin)
    {
        var policy = corsOptions.GetPolicy(corsOptions.DefaultPolicyName);
        var value = origin.GetLeftPart(UriPartial.Authority);

        if (policy is not null && !policy.AllowAnyOrigin && !policy.Origins.Contains(value))
        {
            policy.Origins.Add(value);
        }
    }
}
