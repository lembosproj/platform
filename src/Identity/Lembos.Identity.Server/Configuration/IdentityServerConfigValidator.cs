using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.ServiceDefaults;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Configuration;

/// <summary>Startup validation for <see cref="IdentityServerConfig"/>.</summary>
/// <remarks>
/// Without it, a missing signing key or client base URL shows up far from its cause, as a null dereference inside the
/// OpenIddict registration or the seeder.
/// </remarks>
internal sealed class IdentityServerConfigValidator(IHostEnvironment environment) : IValidateOptions<IdentityServerConfig>
{
    public ValidateOptionsResult Validate(string? name, IdentityServerConfig options)
    {
        List<string> failures = [];

        ValidateSigningMaterial(options, failures);
        ValidateKeyProtection(options, failures);
        ValidateClients(options, failures);
        ValidateDeclaredAccounts(options, failures);
        ValidateExternalProviders(options, failures);
        ValidateSecondFactor(options.Identity.Login.SecondFactor, failures);

        return failures.Count is 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private void ValidateSigningMaterial(IdentityServerConfig options, List<string> failures)
    {
        var signing = options.OpenIdConnect.SigningPrivateKeyBase64;
        var signingPem = options.OpenIdConnect.SigningPrivateKeyPem;
        var encryption = options.OpenIdConnect.EncryptionKeyBase64;

        // Development falls back to self-signed certificates that are regenerated per machine. That is fine
        // there and unacceptable anywhere else: the certificates are ephemeral, so tokens stop validating on
        // restart and no two replicas agree on a key.
        if (environment.IsDevelopment() && !options.OpenIdConnect.HasSigningKey && encryption is null)
        {
            return;
        }

        const string signingKey =
            $"{nameof(IdentityServerConfig.OpenIdConnect)}:{nameof(OpenIdConnectConfig.SigningPrivateKeyBase64)}";
        const string signingPemKey =
            $"{nameof(IdentityServerConfig.OpenIdConnect)}:{nameof(OpenIdConnectConfig.SigningPrivateKeyPem)}";

        if (string.IsNullOrWhiteSpace(signing) && string.IsNullOrWhiteSpace(signingPem))
        {
            failures.Add(
                $"{signingKey} is required outside development. Supply a base64-encoded RSA private key in PEM " +
                $"form, or the PEM itself in {signingPemKey}.");
        }
        else if (!string.IsNullOrWhiteSpace(signing) && !string.IsNullOrWhiteSpace(signingPem))
        {
            // Two keys for one issuer: whichever loses is the one somebody believes tokens are signed with.
            failures.Add($"{signingKey} and {signingPemKey} are both set. Supply the signing key in one form only.");
        }
        else if (!string.IsNullOrWhiteSpace(signing) && !IsBase64(signing))
        {
            failures.Add($"{signingKey} is not valid base64.");
        }

        if (string.IsNullOrWhiteSpace(encryption))
        {
            failures.Add(
                $"{nameof(IdentityServerConfig.OpenIdConnect)}:{nameof(OpenIdConnectConfig.EncryptionKeyBase64)} " +
                "is required outside development. Supply a base64-encoded symmetric key of at least 32 bytes.");
        }
        else if (!IsBase64(encryption, out var decoded))
        {
            failures.Add(
                $"{nameof(IdentityServerConfig.OpenIdConnect)}:{nameof(OpenIdConnectConfig.EncryptionKeyBase64)} " +
                "is not valid base64.");
        }
        else if (decoded.Length < 32)
        {
            failures.Add(
                $"{nameof(IdentityServerConfig.OpenIdConnect)}:{nameof(OpenIdConnectConfig.EncryptionKeyBase64)} " +
                $"decodes to {decoded.Length} bytes; at least 32 are required.");
        }
    }

    /// <summary>The certificate that encrypts the Data Protection key ring.</summary>
    /// <remarks>
    /// Required outside Development, because an absent certificate does not fail: the key ring is written to the
    /// database in plaintext, and nothing downstream looks different. Development is exempt, so a clean checkout
    /// starts.
    /// </remarks>
    private void ValidateKeyProtection(IdentityServerConfig options, List<string> failures)
    {
        var dataProtection = options.DataProtection;

        if (environment.IsDevelopment() && !dataProtection.HasKeyProtectionCertificate)
            return;

        if (!dataProtection.HasKeyProtectionCertificate)
        {
            failures.Add(
                $"{nameof(IdentityServerConfig.DataProtection)}:"
                + $"{nameof(DataProtectionConfig.KeyProtectionCertificateBase64)} is required outside "
                + "development. Without it the Data Protection key ring is persisted unencrypted, and read "
                + "access to that table is enough to forge any cookie this server issues. Supply a "
                + "base64-encoded PKCS#12 certificate, or a PEM pair in "
                + $"{nameof(DataProtectionConfig.KeyProtectionCertificatePem)} and "
                + $"{nameof(DataProtectionConfig.KeyProtectionPrivateKeyPem)}.");

            return;
        }

        failures.AddRange(KeyProtectionCertificate.Validate(
            nameof(IdentityServerConfig.DataProtection),
            dataProtection.KeyProtectionCertificateBase64,
            dataProtection.KeyProtectionCertificatePem,
            dataProtection.KeyProtectionPrivateKeyPem));
    }

    private static void ValidateClients(IdentityServerConfig options, List<string> failures)
    {
        foreach (var (clientId, application) in options.OpenIdConnect.Applications)
        {
            var path = $"OpenIdConnect:Applications:{clientId}";

            if (application.RefreshTokenLifetime is { } lifetime && lifetime <= TimeSpan.Zero)
            {
                failures.Add($"{path}:RefreshTokenLifetime is {lifetime}. It must be positive, or left out to keep "
                             + "the server's fourteen days.");
            }

            var hasServiceName = !string.IsNullOrWhiteSpace(application.ServiceName);
            var hasBaseUrl = !string.IsNullOrWhiteSpace(application.BaseUrl);

            // Both together is allowed and meaningful: appsettings names the service, and a host that knows
            // the concrete address pins it by supplying BaseUrl, which wins. See OpenIdConnectSeeder.

            // A client that receives a redirect needs an origin to build it from. One that only introspects
            // never gets redirected to, so it legitimately has neither — and an optional one with no origin is
            // simply not deployed here.
            if (application.RedirectPaths.Count > 0 && !application.HasOrigin && !application.Optional)
            {
                failures.Add($"{path} declares RedirectPaths but no ServiceName or BaseUrl to resolve them against.");
            }

            // Compared as text at every sign-in, so one that is not a whole address could never match.
            foreach (var uri in application.AllRedirectUris)
            {
                // A path alone reads as a file address on Linux.
                if (!Uri.TryCreate(uri, UriKind.Absolute, out var address) || address.IsFile
                    || address.Fragment.Length > 0)
                {
                    failures.Add($"{path} redirects to '{uri}', which is not an absolute URI without a fragment.");
                }
                else if (address is { IsLoopback: false } && address.Scheme == Uri.UriSchemeHttp)
                {
                    failures.Add(
                        $"{path} redirects to '{uri}'. Plain http is accepted only for a loopback address, "
                        + "because the authorization code travels in the redirect.");
                }
            }

            foreach (var uri in application.AdditionalRedirectUris)
            {
                if (Uri.TryCreate(uri, UriKind.Absolute, out var address) && !address.IsFile
                    && address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
                {
                    failures.Add($"{path}:AdditionalRedirectUris contains '{uri}'. A deployment adds https addresses only.");
                }
            }

            // The server registers the resource before it can ask service discovery for an origin.
            if (!string.IsNullOrWhiteSpace(application.ResourcePath) && application.HasOrigin && !hasBaseUrl)
                failures.Add($"{path}:ResourcePath needs a BaseUrl.");

            // Only the consent page may redirect to these addresses, so an answer that skipped it would also stop there.
            if ((application.ActsThrough is { Length: > 0 } || application.AllRedirectUris.Any())
                && application.ConsentType != OpenIddictConstants.ConsentTypes.Systematic)
            {
                failures.Add(
                    $"{path}:ConsentType must be '{OpenIddictConstants.ConsentTypes.Systematic}' beside RedirectUris or "
                    + "ActsThrough. Any program can use such a client, so a remembered answer would let in one nobody was "
                    + "asked about.");
            }

            // The grant is recorded by client id, so a misspelling would show consent, record nothing, and refuse
            // every exchange that follows.
            if (application.ActsThrough is { Length: > 0 } agent
                && BuiltInServiceAccounts.ForClient(agent) is not { RequiresDelegation: true })
            {
                failures.Add($"{path}:ActsThrough is '{agent}', which is not a service account that acts for a person.");
            }

            // Without PKCE, an intercepted code is redeemable by whoever holds it unless redeeming takes a
            // secret. A public client with neither is an authorization code anybody on the path can spend.
            if (application.GrantTypes.Contains(OpenIddictConstants.GrantTypes.AuthorizationCode)
                && !application.RequireProofKeyForCodeExchange
                && string.IsNullOrWhiteSpace(application.Secret)
                && !(application.Optional && !application.HasOrigin))
            {
                failures.Add(
                    $"{path}:Secret is required: the client redeems authorization codes without PKCE, and without "
                    + "a secret either, an intercepted code is redeemable by anyone.");
            }

            // Matched by name at every authorization, so a misspelling would refuse everybody — or, read the
            // other way round, a role nobody can hold looks like a guard and is a locked door.
            if (!string.IsNullOrWhiteSpace(application.RequiredRole)
                && !BuiltInRoles.All.Any(role => role.Name == application.RequiredRole))
            {
                failures.Add(
                    $"{path}:RequiredRole is '{application.RequiredRole}', which is not a built-in role. Expected "
                    + $"one of: {string.Join(", ", BuiltInRoles.All.Select(role => role.Name))}.");
            }

            if (hasBaseUrl && !Uri.TryCreate(application.BaseUrl, UriKind.Absolute, out _))
            {
                failures.Add($"{path}:BaseUrl must be an absolute URI.");
            }

            if (!string.IsNullOrWhiteSpace(application.PublicKey))
            {
                try
                {
                    ClientKeySets.Of(application.PublicKey);
                }
                catch (CryptographicException error)
                {
                    failures.Add($"{path}:PublicKey is not an RSA or ECDSA public key in PEM: {error.Message}");
                }
            }

            foreach (var grant in application.GrantTypes.Where(grant => !KnownGrantTypes.Contains(grant)))
            {
                failures.Add(
                    $"{path}:GrantTypes contains '{grant}', which is not a grant type this server issues. " +
                    $"Expected one of: {string.Join(", ", KnownGrantTypes)}.");
            }

            // Scopes are matched by name at authorization time, so one that is never registered produces a
            // request rejected as invalid_scope with nothing pointing at the typo.
            foreach (var scope in application.Scopes.Where(scope =>
                         !BuiltInScopes.Contains(scope) && !options.OpenIdConnect.Scopes.ContainsKey(scope)))
            {
                failures.Add(
                    $"{path}:Scopes references '{scope}', which is neither built in nor declared under " +
                    "OpenIdConnect:Scopes.");
            }
        }
    }

    /// <summary>Each of the platform's own machines needs a public key, and none may have a secret.</summary>
    /// <remarks>
    /// Without a key the seeder registers a public client, and every token request is refused as <c>invalid_client</c>,
    /// which reads like a wrong key rather than a missing one. A secret is never read for a machine, so a configured
    /// one suggests a credential that is not in force.
    /// </remarks>
    private static void ValidateDeclaredAccounts(IdentityServerConfig options, List<string> failures)
    {
        foreach (var declared in BuiltInServiceAccounts.All)
        {
            options.OpenIdConnect.Applications.TryGetValue(declared.ClientId, out var configured);

            if (string.IsNullOrWhiteSpace(configured?.PublicKey))
            {
                failures.Add(
                    $"OpenIdConnect:Applications:{declared.ClientId}:PublicKey is empty. The {declared.Name} "
                    + "cannot obtain a token without it; the setup tool mints the key pair.");
            }

            if (!string.IsNullOrWhiteSpace(configured?.Secret))
            {
                failures.Add(
                    $"OpenIdConnect:Applications:{declared.ClientId}:Secret is set, but a machine account "
                    + "authenticates with its key and a secret is never read for it. Remove the setting.");
            }
        }
    }

    private static readonly string[] KnownGrantTypes =
    [
        OpenIddictConstants.GrantTypes.AuthorizationCode,
        OpenIddictConstants.GrantTypes.RefreshToken,
        OpenIddictConstants.GrantTypes.ClientCredentials,
        OpenIddictConstants.GrantTypes.DeviceCode,
        OpenIddictConstants.GrantTypes.Password,
        OpenIddictConstants.GrantTypes.TokenExchange
    ];

    private static readonly string[] BuiltInScopes =
    [
        OpenIddictConstants.Scopes.OpenId,
        OpenIddictConstants.Scopes.Profile,
        OpenIddictConstants.Scopes.Email,
        OpenIddictConstants.Scopes.Roles,
        OpenIddictConstants.Scopes.OfflineAccess,
        OpenIddictConstants.Scopes.Address,
        OpenIddictConstants.Scopes.Phone
    ];

    private void ValidateExternalProviders(IdentityServerConfig options, List<string> failures)
    {
        foreach (var (name, provider) in options.Identity.ExternalProviders)
        {
            if (!provider.Enabled)
                continue;

            var label = $"Identity:ExternalProviders:{name}";

            // A half-configured provider renders a button that fails at the redirect instead of at startup.
            if (string.IsNullOrWhiteSpace(provider.ClientId))
                failures.Add($"{label}:ClientId is required when the provider is enabled.");

            if (string.IsNullOrWhiteSpace(provider.ClientSecret))
                failures.Add($"{label}:ClientSecret is required when the provider is enabled.");

            // The name is the callback's path segment and every account's link to the provider, so it has to
            // survive a URL unescaped.
            if (!name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            {
                failures.Add($"{label} is not a usable name: letters, digits, '-' and '_' only, because it is part "
                             + "of the sign-in callback's address.");
            }

            if (!provider.IsOpenIdConnect)
                continue;

            // Discovery is fetched from the issuer, and a document fetched in clear could name any keys at all.
            if (provider.ResolvedIssuer is not { IsAbsoluteUri: true } issuer)
            {
                failures.Add($"{label} has no issuer: {provider.Type} needs {IssuerSettingsOf(provider.Type)}.");
            }
            else if (issuer.Scheme != Uri.UriSchemeHttps
                     && !(environment.IsDevelopment() && issuer.Scheme == Uri.UriSchemeHttp))
            {
                failures.Add($"{label}'s issuer {issuer} is not https.");
            }
        }

        static string IssuerSettingsOf(ExternalProviderType type) => type switch
        {
            ExternalProviderType.Entra => "TenantId",
            ExternalProviderType.Keycloak => "Url and Realm",
            ExternalProviderType.Okta or ExternalProviderType.Auth0 => "Url",
            _ => "Issuer, exactly as its discovery document states it"
        };
    }

    /// <summary>The remembered-browser window, and an issuer name an authenticator app can show.</summary>

    /// <remarks>
    /// The issuer is the part of an <c>otpauth</c> label before its colon, so a colon in it moves the split and
    /// the app lists the code under a name that is half the issuer and half the address.
    /// </remarks>
    private static void ValidateSecondFactor(SecondFactorConfig secondFactor, List<string> failures)
    {
        if (secondFactor.RememberBrowserFor <= TimeSpan.Zero)
        {
            failures.Add(
                $"Identity:Login:SecondFactor:RememberBrowserFor is {secondFactor.RememberBrowserFor}. It must be "
                + "positive; a browser that should never be remembered is one whose owner leaves the box unticked.");
        }

        if (string.IsNullOrWhiteSpace(secondFactor.IssuerName) || secondFactor.IssuerName.Contains(':'))
        {
            failures.Add(
                $"Identity:Login:SecondFactor:IssuerName is '{secondFactor.IssuerName}'. It must be a name with "
                + "no colon, which is what separates it from the address in an authenticator's label.");
        }
    }

    private static bool IsBase64(string value) => IsBase64(value, out _);

    private static bool IsBase64(string value, out byte[] decoded)
    {
        var buffer = new byte[((value.Length * 3) + 3) / 4];
        if (Convert.TryFromBase64String(value, buffer, out var written))
        {
            decoded = buffer[..written];
            return true;
        }

        decoded = [];
        return false;
    }
}
