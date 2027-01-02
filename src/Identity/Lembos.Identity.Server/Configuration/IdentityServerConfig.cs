using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Lembos.Core.Configuration;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;

// ReSharper disable ClassNeverInstantiated.Global

namespace Lembos.Identity.Server.Configuration;

/// <summary>The root of this service's configuration, bound from <c>appsettings</c> and the environment.</summary>
/// <remarks>
/// Every type in this file ends in <c>Config</c>, never <c>Options</c>: <c>Config</c> is ours and <c>Options</c> is the
/// framework's, such as the <see cref="UserOptions"/>, <see cref="PasswordOptions"/> and <see cref="LockoutOptions"/>
/// that <see cref="LoginConfig"/> holds. A type of ours named <c>IdentityOptions</c> hid
/// <see cref="Microsoft.AspNetCore.Identity.IdentityOptions"/> across the namespace, so a file could bind the wrong
/// type without any error.
/// </remarks>
public class IdentityServerConfig
{
    /// <summary>Which origins a browser may call this service from. Empty means none.</summary>
    public CorsConfig Cors { get; set; } = new();

    public IdentityConfig Identity { get; set; } = new();

    public OpenIdConnectConfig OpenIdConnect { get; set; } = new();

    public InternalListenerConfig Internal { get; set; } = new();

    public DataProtectionConfig DataProtection { get; set; } = new();
}

/// <summary>How the Data Protection key ring is protected where it is stored.</summary>
/// <remarks>
/// The key ring is kept in <c>identity-db</c>, and its keys protect every authentication cookie and antiforgery token
/// this server issues. Without an encryptor the framework writes them in plaintext.
/// </remarks>
public class DataProtectionConfig
{
    /// <summary>A PKCS#12 certificate, base64-encoded, whose key encrypts the key ring at rest.</summary>
    /// <remarks>
    /// A certificate, because <c>ProtectKeysWithCertificate</c> is the framework's own encryptor. A raw key would need
    /// an <c>IXmlEncryptor</c> written by hand, which is cryptography of our own in front of every cookie.
    /// Losing it cannot be undone: the key ring becomes unreadable, and every existing cookie and antiforgery token
    /// with it.
    /// </remarks>
    public string? KeyProtectionCertificateBase64 { get; set; }

    /// <summary>The same certificate as PEM: a TLS secret's <c>tls.crt</c>.</summary>
    public string? KeyProtectionCertificatePem { get; set; }

    /// <summary>The PEM certificate's private key — a TLS secret's <c>tls.key</c>.</summary>
    public string? KeyProtectionPrivateKeyPem { get; set; }

    public bool HasKeyProtectionCertificate => KeyProtectionCertificate.IsSupplied(
        KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);

    public X509Certificate2 GetKeyProtectionCertificate() => KeyProtectionCertificate.Load(
        KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);
}

/// <summary>
/// The internal listener, where the account-management endpoints answer. Only the platform's machines are served there.
/// </summary>
/// <remarks>
/// The port is the second of three guards on the platform's highest-risk endpoints. A value that fails to arrive turns
/// that guard off without any error, and the endpoints answer on the public listener as well.
/// </remarks>
public class InternalListenerConfig
{
    /// <summary>The port the management endpoints answer on, supplied by the app host.</summary>
    /// <remarks>
    /// Null means no port check, for a host started without the second listener. The permission check is what protects
    /// the endpoints, and a developer who runs Identity alone must still reach them.
    /// </remarks>
    public int? Port { get; set; }
}

public class IdentityConfig
{
    /// <summary>
    /// The providers people sign in through, keyed by the name accounts are linked by: <c>github</c>, <c>entra</c>,
    /// <c>keycloak</c>.
    /// </summary>
    /// <remarks>Renaming an entry unlinks everyone who signed in through it.</remarks>
    public Dictionary<string, ExternalProviderConfig> ExternalProviders { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The directory people are members of, sent only when the platform is directory-sourced (ADR010).
    /// </summary>
    public DirectoryConfig Directory { get; set; } = new();

    public DefaultAdminConfig DefaultAdmin { get; set; } = new();

    public LoginConfig Login { get; set; } = new();

    public RateLimitConfig RateLimit { get; set; } = new();
}

/// <summary>
/// The provider whose sign-ins are checked against the directory, and the group the directory reads. With both, a
/// sign-in can check membership the same way the directory read does.
/// </summary>
public class DirectoryConfig
{
    public string? Provider { get; set; }

    /// <summary>
    /// The roster's group as that provider's sign-in names it: a GitHub organisation (several comma-separated), a
    /// GitLab group's full path, an Entra group's object id, an Okta group's name.
    /// </summary>
    public string? Group { get; set; }

    /// <summary>The GitHub organisations that <see cref="Group"/> names. Membership of one is enough.</summary>
    public IReadOnlyList<string> Groups =>
        Group?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>Whether sign-ins through <paramref name="provider"/> are the directory's to answer.</summary>
    public bool Reads(string provider) =>
        Provider is { Length: > 0 } && string.Equals(Provider, provider, StringComparison.OrdinalIgnoreCase);
}


/// <summary>Per-address request budgets for the endpoints that accept credentials.</summary>
public class RateLimitConfig
{
    public RateLimitWindow Interactive { get; set; } = new() { PermitLimit = 20 };

    public RateLimitWindow Token { get; set; } = new() { PermitLimit = 120 };

    public RateLimitWindow Client { get; set; } = new() { PermitLimit = 30 };

    public RateLimitWindow Refresh { get; set; } = new() { PermitLimit = 600 };
}

/// <summary>What a sign-in provider is: a well-known one, or <see cref="Generic"/> for any other.</summary>
/// <remarks>
/// Every type but GitHub is an OpenID Connect provider discovered from its issuer. A type knows only how to spell that
/// issuer from what an operator has (a tenant id, an org URL, a realm) and which claim names the person. GitHub offers
/// people only OAuth, so it goes through OpenIddict's GitHub web provider.
/// </remarks>
public enum ExternalProviderType
{
    Generic,
    GitHub,
    GitLab,
    Entra,
    Okta,
    Keycloak,
    Auth0,
    Google
}

/// <summary>One provider people sign in through.</summary>
public class ExternalProviderConfig
{
    public bool Enabled { get; set; }

    public ExternalProviderType Type { get; set; } = ExternalProviderType.Generic;

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Scopes asked for beyond the type's own: <c>openid</c>, <c>profile</c>, <c>email</c> for OpenID Connect.
    /// </summary>
    public List<string> Scopes { get; set; } = [];

    /// <summary>
    /// Treats this provider's email address as verified even when it sends no <c>email_verified</c> claim.
    /// </summary>
    /// <remarks>
    /// Keep it off unless the provider verifies addresses itself. Matching an existing account on an address nobody
    /// proved gives that account to whoever claimed the address at the provider.
    /// </remarks>
    public bool TrustsEmailVerification { get; set; }

    /// <summary>The issuer, exactly as its discovery document states it. Generic providers only.</summary>
    public Uri? Issuer { get; set; }

    /// <summary>
    /// Where the provider is: GitLab's instance, Okta's org or authorization server, Keycloak's server, Auth0's tenant.
    /// </summary>
    public Uri? Url { get; set; }

    /// <summary>Entra's directory (tenant) id.</summary>
    public string? TenantId { get; set; }

    public string? Realm { get; set; }

    /// <summary>What the sign-in button calls it: the type's own name, or the entry's for a generic one.</summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// The claim that identifies the person at this provider, stored as the external login's key. The type's own
    /// when unset.
    /// </summary>
    /// <remarks>The key must be the value the directory lists the person by (ADR010).</remarks>
    public string? SubjectClaim { get; set; }

    /// <summary>
    /// Which claims a person's address and name are read from. Each is an ordered list, and its first present claim
    /// wins. A field left empty uses the type's own (<see cref="DefaultClaims"/>).
    /// </summary>
    /// <remarks>The subject has no selector: <see cref="SubjectClaim"/> sets it (ADR010).</remarks>
    public ExternalProviderClaimsConfig Claims { get; set; } = new();

    /// <summary>What each type reads a person's address and name from, unless <see cref="Claims"/> sets them.</summary>
    /// <remarks>
    /// Entra's <c>email</c> claim is optional and often empty, so its address falls back to the sign-in name, which in
    /// most tenants is an address.
    /// </remarks>
    public static (string[] Email, string[] Name) DefaultClaims(ExternalProviderType type) => type switch
    {
        ExternalProviderType.GitHub => (["email"], ["name", "login"]),
        ExternalProviderType.Entra => (["email", "preferred_username", "upn"], ["name"]),
        _ => (["email"], ["name", "preferred_username"])
    };

    public IReadOnlyList<string> ResolvedEmailClaims => Claims.Email.Count > 0 ? Claims.Email : DefaultClaims(Type).Email;

    public IReadOnlyList<string> ResolvedNameClaims => Claims.Name.Count > 0 ? Claims.Name : DefaultClaims(Type).Name;

    public bool IsOpenIdConnect => Type is not ExternalProviderType.GitHub;

    /// <summary>
    /// The issuer this entry's type spells from its settings; null when a setting it needs is missing.
    /// </summary>
    /// <remarks>
    /// Spelled exactly as each provider's discovery document states it, because the client refuses a document whose
    /// issuer differs from the one it asked for (RFC 8414). A Keycloak URL keeps its path, which older servers
    /// mount under <c>/auth</c>.
    /// </remarks>
    public Uri? ResolvedIssuer => Type switch
    {
        ExternalProviderType.Generic => Issuer,
        ExternalProviderType.GitLab => Url ?? new Uri("https://gitlab.com"),
        ExternalProviderType.Entra when TenantId is { Length: > 0 } tenant =>
            new Uri($"https://login.microsoftonline.com/{tenant}/v2.0"),
        ExternalProviderType.Keycloak when Url is not null && Realm is { Length: > 0 } realm =>
            new Uri($"{Url.AbsoluteUri.TrimEnd('/')}/realms/{realm}"),
        ExternalProviderType.Okta or ExternalProviderType.Auth0 => Url,
        ExternalProviderType.Google => new Uri("https://accounts.google.com"),
        _ => null
    };

    /// <summary>
    /// The origin a sign-in through this provider is redirected to. Null when its issuer cannot be spelled.
    /// </summary>
    /// <remarks>
    /// A form-action source on this server's pages: both ways out to a provider are form posts answered by a redirect,
    /// and browsers check that redirect against form-action. A generic provider that serves its authorization endpoint
    /// away from its issuer would need its origin named.
    /// </remarks>
    public string? AuthorizationOrigin => Type is ExternalProviderType.GitHub
        ? "https://github.com"
        : ResolvedIssuer?.GetLeftPart(UriPartial.Authority);

    public string ResolvedSubjectClaim =>
        SubjectClaim is { Length: > 0 } claim ? claim
        : Type is ExternalProviderType.Entra ? "oid"
        : OpenIddictConstants.Claims.Subject;

    public string ResolvedDisplayName(string name) => DisplayName ?? Type switch
    {
        ExternalProviderType.GitHub => "GitHub",
        ExternalProviderType.GitLab => "GitLab",
        ExternalProviderType.Entra => "Microsoft",
        ExternalProviderType.Okta => "Okta",
        ExternalProviderType.Google => "Google",
        _ => name
    };
}

public class ExternalProviderClaimsConfig
{
    public List<string> Email { get; set; } = [];

    public List<string> Name { get; set; } = [];
}

public class OpenIdConnectConfig
{
    /// <summary>The issuer this server stamps on tokens, and validates them against.</summary>
    /// <remarks>
    /// Without it OpenIddict takes the issuer from the base URI each request arrives on. A token minted on one origin
    /// is then refused on another, or behind a proxy whose public host differs. Null keeps that per-request behaviour,
    /// which is fine for a development run with one listener.
    /// </remarks>
    public string? Issuer { get; set; }

    /// <summary>
    /// The client applications this server issues tokens to, keyed by client id. The seeder reconciles them, so adding
    /// a client is a configuration change.
    /// </summary>
    public Dictionary<string, OpenIdConnectApplicationConfig> Applications { get; set; } = [];

    /// <summary>Scopes registered on the server, keyed by scope name.</summary>
    public Dictionary<string, OpenIdConnectScopeConfig> Scopes { get; set; } = [];

    public string? SigningPrivateKeyBase64 { get; set; }

    /// <summary>
    /// The signing key as PEM rather than base64-encoded PEM: a TLS secret's <c>tls.key</c>, which a deployment can
    /// reference without encoding it again.
    /// </summary>
    public string? SigningPrivateKeyPem { get; set; }

    public bool HasSigningKey => SigningPrivateKeyBase64 is not null || SigningPrivateKeyPem is not null;

    public string? EncryptionKeyBase64 { get; set; }

    public SymmetricSecurityKey GetEncryptionKey()
    {
        return new SymmetricSecurityKey(
            Convert.FromBase64String(EncryptionKeyBase64!));
    }

    public SigningCredentials GetSigningCredentials()
    {
        var privateKeyPem = SigningPrivateKeyPem
                            ?? Encoding.UTF8.GetString(Convert.FromBase64String(SigningPrivateKeyBase64!));

        var key = RSA.Create();
        key.ImportFromPem(privateKeyPem);

        // RS256, the JWS name, not RsaSha256Signature: that is the same algorithm under its XML-signature URI,
        // which lands in every token's `alg` header. .NET validators accept both; a relying party that reads JWS
        // names only — Temporal's web UI, any Go or Node client — refuses every ID token as malformed.
        return new SigningCredentials(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256);
    }
}

/// <summary>One registered client application.</summary>
/// <remarks>
/// Addresses are a <see cref="ServiceName"/> plus paths, resolved through service discovery, so the same configuration
/// works locally, in CI and in a cluster. <see cref="BaseUrl"/> is for a client the platform does not host.
/// </remarks>
public class OpenIdConnectApplicationConfig
{
    public string? DisplayName { get; set; }

    /// <summary>
    /// The service-discovery name for this client's origin, such as <c>https+http://portal</c>. Used when
    /// <see cref="BaseUrl"/> is not set.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// An absolute origin. It takes precedence over <see cref="ServiceName"/>, so a host that knows where it placed the
    /// client can pin the exact address.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Set for a confidential client; leave empty for a public one such as a browser app.</summary>
    public string? Secret { get; set; }

    /// <summary>
    /// The public half of the key a confidential client signs its assertions with (RFC 7523, <c>private_key_jwt</c>),
    /// as a SubjectPublicKeyInfo PEM. The platform's own machines authenticate only this way (ADR006).
    /// <see cref="Secret"/> is for the interactive web clients.
    /// </summary>
    public string? PublicKey { get; set; }

    public string ApplicationType { get; set; } = OpenIddictConstants.ApplicationTypes.Web;

    /// <summary>
    /// <c>explicit</c>, <c>implicit</c>, <c>external</c> or <c>systematic</c>. The default, <c>explicit</c>, asks the
    /// user before releasing their data.
    /// </summary>
    public string ConsentType { get; set; } = OpenIddictConstants.ConsentTypes.Explicit;

    /// <summary>Paths on the resolved origin the authorization response may be returned to.</summary>
    public List<string> RedirectPaths { get; set; } = [];

    /// <summary>
    /// Whole addresses the authorization response may be returned to, for a client with no origin of its own: a program
    /// on a person's machine. A loopback address written without a port accepts any port (RFC 8252).
    /// </summary>
    public List<string> RedirectUris { get; set; } = [];

    /// <summary>
    /// The addresses a deployment adds to <see cref="RedirectUris"/>, such as a hosted AI tool's. A list of their own,
    /// because configuration merges two lists by position: added to the first, they would replace the shipped ones.
    /// </summary>
    public List<string> AdditionalRedirectUris { get; set; } = [];

    public IEnumerable<string> AllRedirectUris => RedirectUris.Concat(AdditionalRedirectUris);

    /// <summary>Paths on the resolved origin an end-session response may be returned to.</summary>
    public List<string> PostLogoutRedirectPaths { get; set; } = [];

    /// <summary>
    /// Grant types this client may use, such as <c>authorization_code</c>, <c>refresh_token</c> or
    /// <c>client_credentials</c>. The matching endpoint and response-type permissions follow from them.
    /// </summary>
    public List<string> GrantTypes { get; set; } = [];

    public List<string> Scopes { get; set; } = [];

    /// <summary>
    /// What <see cref="AllRedirectUris"/> adds to the consent page's <c>form-action</c>: browsers check the redirect that
    /// answers the consent form against it.
    /// </summary>
    public IEnumerable<string> RedirectSources => AllRedirectUris
        .Select(uri => new Uri(uri, UriKind.Absolute))
        .Select(uri => uri switch
        {
            { IsLoopback: true, IsDefaultPort: true } => $"{uri.Scheme}://{uri.Host}:*",
            _ when uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps =>
                uri.GetLeftPart(UriPartial.Authority),
            _ => $"{uri.Scheme}:"
        })
        .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The path on <see cref="BaseUrl"/> of the API this client's tokens are for. Clients name it in every request as the
    /// <c>resource</c> (RFC 8707), and one that is not registered is refused.
    /// </summary>
    public string? ResourcePath { get; set; }

    /// <summary>
    /// The service account that acts for whoever signs in through this client. Accepting the consent screen authorises
    /// both (ADR006).
    /// </summary>
    public string? ActsThrough { get; set; }

    /// <summary>
    /// Grants the introspection endpoint, for a resource server that validates tokens by calling back here.
    /// </summary>
    public bool AllowIntrospection { get; set; }

    /// <summary>Requires PKCE. On by default.</summary>
    /// <remarks>
    /// Off only for a confidential client that cannot send a code challenge, such as Temporal's web UI (ADR006). The
    /// validator refuses it off on a public client.
    /// </remarks>
    public bool RequireProofKeyForCodeExchange { get; set; } = true;

    /// <summary>
    /// The built-in role a person must hold for this server to authorize them to this client. Empty lets
    /// anyone who can sign in.
    /// </summary>
    /// <remarks>
    /// For a client that only authenticates, such as Temporal's web UI. Nothing after this server decides access, so it
    /// decides before a code is issued (ADR006).
    /// </remarks>
    public string? RequiredRole { get; set; }

    /// <summary>Whether someone holding <paramref name="roles"/> may sign in to this client.</summary>
    /// <remarks>
    /// One definition for the refusal and for the account page's list of applications, so the page never offers a
    /// link that ends in "access denied".
    /// </remarks>
    public bool Admits(IEnumerable<string> roles) =>
        string.IsNullOrWhiteSpace(RequiredRole) || roles.Contains(RequiredRole, StringComparer.OrdinalIgnoreCase);

    /// <summary>Registered only where the host supplies an origin, for a client a deployment may leave out.</summary>
    /// <remarks>
    /// Temporal's web UI is optional. The registration's shape (paths, grants, the required role) is declared here
    /// once, and the app host and the chart add only the origin and the secret where the UI runs.
    /// </remarks>
    public bool Optional { get; set; }

    /// <summary>
    /// How long this client's refresh tokens live without being used, where that should be shorter than the
    /// server's fourteen days. Null keeps the server's.
    /// </summary>
    /// <remarks>
    /// For a client whose own sign-in ends sooner: the Portal's ends after eight hours idle. Refresh tokens are
    /// replaced on every use, so this is an idle limit, and a session in use renews.
    /// </remarks>
    public TimeSpan? RefreshTokenLifetime { get; set; }

    public bool HasOrigin => !string.IsNullOrWhiteSpace(BaseUrl) || !string.IsNullOrWhiteSpace(ServiceName);
}

public class OpenIdConnectScopeConfig
{
    public string? DisplayName { get; set; }

    /// <summary>Audiences that tokens carrying this scope are valid for.</summary>
    public List<string> Resources { get; set; } = [];
}

public class DefaultAdminConfig
{
    public string? Email { get; set; }
    public string? Password { get; set; }
}

public class LoginConfig
{
    public UserOptions User { get; set; } = new();
    public PasswordOptions Password { get; set; } = new();

    /// <summary>
    /// Brute-force protection for the login form and the token endpoint. Defaults to the framework's 5 attempts in 5
    /// minutes; raise the window rather than turning it off.
    /// </summary>
    public LockoutOptions Lockout { get; set; } = new();

    /// <summary>Enables the resource owner password grant on the token endpoint. Off by default.</summary>
    /// <remarks>
    /// The client has to collect and forward the user's password. That rules out federation, passkeys and second
    /// factors, and lets anyone test passwords at the token endpoint. OAuth 2.1 removes the grant. Enable it only for a
    /// first-party client that cannot use a flow with a redirect.
    /// </remarks>
    public bool AllowPasswordGrant { get; set; }

    public SecondFactorConfig SecondFactor { get; set; } = new();
}

/// <summary>The authenticator code a password account adds to its password, and who must have one.</summary>
public class SecondFactorConfig
{
    /// <summary>
    /// Whether an account holding the Administrator role needs a second factor to sign in with its password. Null
    /// decides by environment: on, except in Development.
    /// </summary>
    public bool? RequiredForAdministrators { get; set; }

    /// <summary>How long "remember this browser" spares a browser the code. Not renewed by use.</summary>
    /// <remarks>
    /// Not renewed, because a window renewed at each sign-in would remember for ever a browser used once a week, such
    /// as one on a laptop that was lost.
    /// </remarks>
    public TimeSpan RememberBrowserFor { get; set; } = TimeSpan.FromDays(14);

    /// <summary>The name an authenticator app lists the code under, beside the person's address.</summary>
    public string IssuerName { get; set; } = "Lembos";
}
