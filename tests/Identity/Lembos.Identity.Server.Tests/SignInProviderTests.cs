using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Client;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// The providers people sign in through: what each type makes of the settings it is given, and what reaches the
/// client.
/// </summary>
[TestClass]
public class SignInProviderTests
{
    private sealed class ProductionHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Lembos.Identity.Server";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IdentityServerConfig Bound(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, string? (setting) => setting.Value))
            .Build();

        var config = new IdentityServerConfig();
        configuration.Bind(config);
        return config;
    }

    private static IReadOnlyList<string> ProviderFailures(IdentityServerConfig config) =>
    [
        .. (new IdentityServerConfigValidator(new ProductionHost()).Validate(null, config).Failures ?? [])
            .Where(failure => failure.StartsWith("Identity:ExternalProviders:", StringComparison.Ordinal))
    ];

    private static ExternalProviderConfig Enabled(ExternalProviderType type) =>
        new() { Enabled = true, Type = type, ClientId = "client", ClientSecret = "secret" };

    // Why: the client refuses a discovery document whose issuer differs from the one it asked for (RFC 8414), so an
    // issuer spelled from a tenant id or a realm has to match the provider's to the character — a trailing segment
    // wrong and every sign-in through it fails at the first redirect, long after the setting was written.
    [TestMethod]
    [DataRow(ExternalProviderType.GitLab, null, null, null, "https://gitlab.com/")]
    [DataRow(ExternalProviderType.GitLab, "https://git.example.com", null, null, "https://git.example.com/")]
    [DataRow(ExternalProviderType.Entra, null, "contoso", null, "https://login.microsoftonline.com/contoso/v2.0")]
    [DataRow(ExternalProviderType.Keycloak, "https://sso.example.com", null, "acme", "https://sso.example.com/realms/acme")]
    [DataRow(ExternalProviderType.Keycloak, "https://sso.example.com/auth/", null, "acme", "https://sso.example.com/auth/realms/acme")]
    [DataRow(ExternalProviderType.Okta, "https://acme.okta.com/oauth2/default", null, null, "https://acme.okta.com/oauth2/default")]
    [DataRow(ExternalProviderType.Google, null, null, null, "https://accounts.google.com/")]
    public void EachTypeSpellsItsIssuer(
        ExternalProviderType type, string? url, string? tenantId, string? realm, string expected)
    {
        var provider = new ExternalProviderConfig
        {
            Type = type,
            Url = url is null ? null : new Uri(url),
            TenantId = tenantId,
            Realm = realm
        };

        Assert.AreEqual(expected, provider.ResolvedIssuer?.AbsoluteUri);
    }

    // Why: GitHub has no issuer to discover — it speaks only OAuth — so it must not be handed one, or it would be
    // registered as an OpenID Connect provider that cannot answer a discovery request.
    [TestMethod]
    public void GitHubHasNoIssuer_AndIsNotOpenIdConnect()
    {
        var gitHub = Enabled(ExternalProviderType.GitHub);

        Assert.IsNull(gitHub.ResolvedIssuer);
        Assert.IsFalse(gitHub.IsOpenIdConnect);
        Assert.IsEmpty(ProviderFailures(new IdentityServerConfig { Identity = { ExternalProviders = { ["GitHub"] = gitHub } } }));
    }

    // Why: signing in or linking through a provider is a form post redirected to it, and form-action governs that
    // redirect. An origin missing from the policy blocks the redirect in the browser — the button does nothing, and
    // the reason is only in the console.
    [TestMethod]
    [DataRow(ExternalProviderType.GitHub, null, null, null, "https://github.com")]
    [DataRow(ExternalProviderType.Entra, null, "contoso", null, "https://login.microsoftonline.com")]
    [DataRow(ExternalProviderType.Keycloak, "https://sso.example.com:8443/auth/", null, "acme", "https://sso.example.com:8443")]
    [DataRow(ExternalProviderType.Google, null, null, null, "https://accounts.google.com")]
    [DataRow(ExternalProviderType.Okta, null, null, null, null)]
    public void EachTypeNamesTheOriginItsSignInIsRedirectedTo(
        ExternalProviderType type, string? url, string? tenantId, string? realm, string? expected)
    {
        var provider = new ExternalProviderConfig
        {
            Type = type,
            Url = url is null ? null : new Uri(url),
            TenantId = tenantId,
            Realm = realm
        };

        Assert.AreEqual(expected, provider.AuthorizationOrigin);
    }

    // Why: Entra's subject differs per application, so an account linked by it could never be matched to the object
    // id its directory lists the person by — every person provisioned from Entra would be refused at sign-in.
    [TestMethod]
    public void EntraLinksByObjectId_OthersBySubject_AndAStatedClaimWins()
    {
        Assert.AreEqual("oid", Enabled(ExternalProviderType.Entra).ResolvedSubjectClaim);
        Assert.AreEqual("sub", Enabled(ExternalProviderType.Okta).ResolvedSubjectClaim);
        Assert.AreEqual("sub", Enabled(ExternalProviderType.Generic).ResolvedSubjectClaim);

        var stated = Enabled(ExternalProviderType.Generic);
        stated.SubjectClaim = "employee_id";
        Assert.AreEqual("employee_id", stated.ResolvedSubjectClaim);
    }

    // Why: Entra sends `email` only for a mailbox, so read by the default every other provider uses, most of a tenant
    // would sign in with no address. A rewrite replaces the type's choice outright, and the first claim present wins.
    [TestMethod]
    public void AnAddressIsReadFromTheFirstClaimPresent_TheTypesOwnUnlessRewritten()
    {
        var entra = Enabled(ExternalProviderType.Entra);
        var signedIn = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [
                new System.Security.Claims.Claim("preferred_username", "ada@contoso.example"),
                new System.Security.Claims.Claim("upn", "ada@contoso.onmicrosoft.com"),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "Ada")
            ], "test"));

        Assert.AreEqual("ada@contoso.example", Endpoints.OpenIdConnectEndpoints.FirstOf(signedIn, entra.ResolvedEmailClaims));
        Assert.AreEqual("Ada", Endpoints.OpenIdConnectEndpoints.FirstOf(signedIn, entra.ResolvedNameClaims));

        entra.Claims.Email = ["upn"];
        Assert.AreEqual("ada@contoso.onmicrosoft.com", Endpoints.OpenIdConnectEndpoints.FirstOf(signedIn, entra.ResolvedEmailClaims));
    }

    // Why: a type missing the setting its issuer is spelled from renders a button that fails at the redirect. Refused
    // at startup instead, naming the setting the type needs rather than an issuer the operator never had to type.
    [TestMethod]
    public void ATypeMissingWhatItsIssuerIsSpelledFrom_IsRefused_NamingTheSetting()
    {
        var config = new IdentityServerConfig
        {
            Identity =
            {
                ExternalProviders =
                {
                    ["Entra"] = Enabled(ExternalProviderType.Entra),
                    ["Keycloak"] = Enabled(ExternalProviderType.Keycloak)
                }
            }
        };

        var failures = ProviderFailures(config);

        Assert.Contains("Identity:ExternalProviders:Entra has no issuer: Entra needs TenantId.", failures);
        Assert.Contains("Identity:ExternalProviders:Keycloak has no issuer: Keycloak needs Url and Realm.", failures);
    }

    // Why: the discovery document names the keys every identity token is checked against. Fetched in clear, anyone on
    // the path could name their own, and sign in as anybody.
    [TestMethod]
    public void AnIssuerOutsideHttps_IsRefused_OutsideDevelopment()
    {
        var generic = Enabled(ExternalProviderType.Generic);
        generic.Issuer = new Uri("http://sso.example.com");

        var failures = ProviderFailures(new IdentityServerConfig { Identity = { ExternalProviders = { ["Corporate"] = generic } } });

        Assert.Contains("Identity:ExternalProviders:Corporate's issuer http://sso.example.com/ is not https.", failures);
    }

    // Why: the name is the callback's path segment and every account's link to the provider. A space or a slash would
    // be escaped on the way out and arrive as another provider's name, or none.
    [TestMethod]
    public void ANameThatCannotBeACallbackPath_IsRefused()
    {
        var google = Enabled(ExternalProviderType.Google);

        var failures = ProviderFailures(new IdentityServerConfig { Identity = { ExternalProviders = { ["Google Workspace"] = google } } });

        Assert.ContainsSingle(failures.Where(failure => failure.Contains("is not a usable name", StringComparison.Ordinal)));
    }

    // Why: the app host and the chart both deliver these as configuration keys, and a type that fails to bind falls
    // back to Generic — a provider with no issuer, refused for a reason that names the wrong cause.
    [TestMethod]
    public void AProviderBindsFromItsKeys_AndIsFoundWhateverTheCase()
    {
        var config = Bound(
            ("Identity:ExternalProviders:Entra:Enabled", "true"),
            ("Identity:ExternalProviders:Entra:Type", "Entra"),
            ("Identity:ExternalProviders:Entra:TenantId", "contoso"),
            ("Identity:ExternalProviders:Entra:Scopes:0", "offline_access"));

        var entra = config.Identity.ExternalProviders["entra"];

        Assert.AreEqual(ExternalProviderType.Entra, entra.Type);
        Assert.AreEqual("https://login.microsoftonline.com/contoso/v2.0", entra.ResolvedIssuer?.AbsoluteUri);
        Assert.AreSequenceEqual(["offline_access"], entra.Scopes);
    }

    // Why: what the sign-in page offers is whatever the client has registered. An entry that reached configuration and
    // not the client would be a provider nobody can choose; one registered under another name would link accounts
    // to a provider the directory does not know.
    [TestMethod]
    public void EveryEnabledProviderIsRegistered_UnderItsOwnName()
    {
        var keycloak = Enabled(ExternalProviderType.Keycloak);
        keycloak.Url = new Uri("https://sso.example.com");
        keycloak.Realm = "acme";

        var entra = Enabled(ExternalProviderType.Entra);
        entra.TenantId = "contoso";

        var config = new IdentityServerConfig
        {
            Identity =
            {
                ExternalProviders =
                {
                    ["GitHub"] = Enabled(ExternalProviderType.GitHub),
                    ["Keycloak"] = keycloak,
                    ["Corporate"] = entra,
                    ["Off"] = new ExternalProviderConfig { Type = ExternalProviderType.Google }
                }
            }
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpenIdConnectServices(config, isDevelopment: true);

        using var provider = services.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue.Registrations;

        Assert.AreSequenceEqual(
            ["Corporate", "GitHub", "Keycloak"],
            registrations.Select(registration => registration.ProviderName!).Order().ToList());

        var corporate = registrations.Single(registration => registration.ProviderName == "Corporate");
        Assert.AreEqual("https://login.microsoftonline.com/contoso/v2.0", corporate.Issuer?.AbsoluteUri);
        Assert.AreEqual("Microsoft", corporate.ProviderDisplayName);
        Assert.AreEqual("connect/callback/login/corporate", corporate.RedirectUri?.OriginalString);
    }
}
