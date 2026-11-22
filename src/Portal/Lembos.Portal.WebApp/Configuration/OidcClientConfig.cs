using System.Security.Cryptography;
using Lembos.Core.Configuration;
using Lembos.Identity.Client;

namespace Lembos.Portal.WebApp.Configuration;

/// <summary>
/// Where Identity lives and who this Portal signs in as.
/// </summary>
/// <remarks>
/// The Portal is an OAuth client, not a resource server: it runs a code flow and never validates a token itself. So
/// this is not <c>ResourceServerConfig</c>, whose audience and introspection endpoint mean nothing here.
/// </remarks>
public sealed class OidcClientConfig : IValidatableConfig
{
    public const string SectionName = "Identity";

    /// <summary>
    /// The authority, which is also the issuer every token is checked against.
    /// </summary>
    /// <remarks>
    /// A service-discovery name, resolved to an origin when this section is loaded. It must resolve to Identity's
    /// <b>public</b> origin. OpenIddict takes the issuer from the base URI a request arrived on, so a token issued on
    /// the public listener is refused on the management one.
    /// </remarks>
    public string Url { get; set; } = string.Empty;

    public string ClientId { get; set; } = "portal";

    /// <summary>Injected by the app host; never written in this service's settings.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// The private key the Portal's watcher signs its token requests with: PKCS#8 PEM, made by the setup tool and
    /// injected by the app host.
    /// </summary>
    /// <remarks>
    /// The one credential the Portal holds that is not the person's (ADR013). Required, because without it no page
    /// updates by itself, and nothing on screen would say so.
    /// </remarks>
    public string WatcherPrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// The scopes the Portal asks for. Without <c>platform</c>, which carries the API audiences, sign-in succeeds and
    /// every Orchestrator call is refused.
    /// </summary>
    public List<string> Scopes { get; set; } =
        ["openid", "profile", "email", "roles", "offline_access", "platform"];

    public OidcClientConfig Resolved(Func<string?, string?> resolve)
    {
        Url = resolve(Url) ?? Url;
        return this;
    }

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
            yield return $"{SectionName}:Url is empty. There is no Identity Server to sign in against.";

        if (string.IsNullOrWhiteSpace(ClientId))
            yield return $"{SectionName}:ClientId is empty.";

        if (string.IsNullOrWhiteSpace(ClientSecret))
        {
            yield return $"{SectionName}:ClientSecret is empty. The app host supplies it — a missing one is "
                         + "reported by the token endpoint as invalid_client, which looks like a wrong secret.";
        }

        if (string.IsNullOrWhiteSpace(WatcherPrivateKey))
        {
            yield return $"{SectionName}:WatcherPrivateKey is empty. The app host supplies it — without it no "
                         + "page keeps up with the server, and the Orchestrator reports the missing key as "
                         + "invalid_client, which looks like a wrong one.";
        }
        else if (KeyProblem(WatcherPrivateKey) is { } problem)
        {
            yield return $"{SectionName}:WatcherPrivateKey is not a private key an assertion can be signed with: {problem}";
        }

        if (!Scopes.Contains("platform", StringComparer.Ordinal))
        {
            yield return $"{SectionName}:Scopes does not include 'platform'. Sign-in would succeed and every "
                         + "Orchestrator call would be refused for want of an audience.";
        }

        if (!Scopes.Contains("openid", StringComparer.Ordinal))
            yield return $"{SectionName}:Scopes does not include 'openid'. That is not an OIDC flow.";
    }

    private static string? KeyProblem(string pem)
    {
        try
        {
            SigningKey.FromPem(pem);
            return null;
        }
        catch (Exception failure) when (failure is CryptographicException or ArgumentException)
        {
            return failure.Message;
        }
    }
}
