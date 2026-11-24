using Lembos.Core.Configuration;

namespace Lembos.ServiceDefaults.Api.Auth;

/// <summary>
/// How an API validates the tokens it is handed, and who it introspects them with.
/// </summary>
/// <remarks>
/// Bound and checked in one place rather than read key by key inside the OpenIddict registration. Read key by
/// key, a missing value would produce whichever failure the reading order reached first, and nothing would look
/// at the four together. An audience configured without a client id is not a token problem, but it would be
/// reported as one.
/// </remarks>
public sealed class ResourceServerConfig : IValidatableConfig
{
    public const string SectionName = "Identity";

    /// <summary>
    /// The Identity Server's origin.
    /// </summary>
    /// <remarks>
    /// Written as a service-discovery name (<c>https+http://identity</c>) so the same value works locally,
    /// in CI and behind an ingress. It is <b>resolved to a concrete origin as this section is loaded</b>, so
    /// every consumer holds something usable and none of them needs to read <c>IConfiguration</c> again.
    /// <para>
    /// Resolved rather than left as a name, because it is compared against the <c>iss</c> claim on every
    /// token and is the base for the introspection call. OpenIddict is handed a value, not something it can
    /// resolve later.
    /// </para>
    /// </remarks>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Where this API reaches Identity from inside the deployment, such as its Kubernetes Service. Empty reaches it
    /// at <see cref="Url"/>.
    /// </summary>
    /// <remarks>
    /// Discovery and introspection go here, and <see cref="Url"/> stays the issuer every token is checked against.
    /// Identity pins its issuer and builds the discovery document's endpoints from the address it was asked at, so
    /// the document fetched here names the public issuer and an introspection endpoint at this address. Without
    /// it, every request this API authenticates depends on the public route to Identity: the load balancer and the
    /// ingress controller. When that route breaks, no request is served at all.
    /// </remarks>
    public string InternalUrl { get; set; } = string.Empty;

    /// <summary>
    /// The audience this API accepts. A token minted for another one is rejected rather than merely
    /// unauthorized, which is the difference between "not for you" and "not allowed".
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    /// <summary>Supplied by the app host, so the registered value and the used value are one string.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// How long an introspected token's principal is reused before Identity is asked again.
    /// </summary>
    /// <remarks>
    /// Thirty seconds by default: long enough that a page firing several queries costs one introspection,
    /// short enough that revoking a token — archiving its account, changing its roles — takes effect within
    /// the time it takes somebody to notice it did not. Zero switches the cache off and asks Identity on every
    /// request, at the cost of one Identity round trip and a role-table read per call. See
    /// <see cref="IntrospectionCache"/>.
    /// </remarks>
    public TimeSpan IntrospectionCacheLifetime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The bootstrap administrator, as far as a resource server is concerned: an address it seeds a
    /// principal against.
    /// </summary>
    /// <remarks>
    /// Part of this section because that is where the platform contract puts it, and it has to be modelled
    /// somewhere or strict binding rejects it as an unknown key. The password is deliberately absent — only
    /// Identity holds credentials, and a resource server that could read one would be a place to leak it.
    /// </remarks>
    public DefaultAdminConfig DefaultAdmin { get; set; } = new();

    /// <summary>
    /// Turns a service-discovery name into the concrete origin it points at, once, at load time.
    /// </summary>
    /// <param name="resolve">
    /// <c>IConfiguration.ResolveServiceUrl</c>, passed as a function rather than taken as a dependency: the
    /// host publishes resolved endpoints as configuration, and a configuration type that reached for
    /// configuration to finish binding itself would be circular.
    /// </param>
    /// <remarks>
    /// Done here so that no consumer needs the raw configuration. Resolving at the point of use would need an
    /// <c>IConfiguration</c> parameter on the registration extension only to look up one key. That would give
    /// every caller a second source of settings, next to the typed one it is handed.
    /// </remarks>
    public ResourceServerConfig Resolved(Func<string?, string?> resolve)
    {
        Url = resolve(Url) ?? Url;

        if (!string.IsNullOrWhiteSpace(InternalUrl))
            InternalUrl = resolve(InternalUrl) ?? InternalUrl;

        return this;
    }

    public IEnumerable<string> Validate()
    {
        // Every one of these is required once the section exists at all. The section being absent is the
        // supported "no Identity deployed yet" case, and is handled before this runs.
        if (string.IsNullOrWhiteSpace(Url))
            yield return $"{SectionName}:Url is empty. There is no issuer to validate tokens against.";

        if (!string.IsNullOrWhiteSpace(InternalUrl)
            && (!Uri.TryCreate(InternalUrl, UriKind.Absolute, out var internalUrl)
                || internalUrl.Scheme is not ("https" or "http")))
        {
            yield return $"{SectionName}:InternalUrl is '{InternalUrl}', which is not an absolute http or https URL. "
                         + "Remove it to reach Identity at the issuer's address.";
        }

        if (IntrospectionCacheLifetime < TimeSpan.Zero)
        {
            yield return $"{SectionName}:IntrospectionCacheLifetime is {IntrospectionCacheLifetime}. Zero asks "
                         + "Identity on every request; a negative value means nothing.";
        }

        if (string.IsNullOrWhiteSpace(Audience))
        {
            yield return $"{SectionName}:Audience is empty. Every token would be refused as minted for "
                         + "another API.";
        }

        if (string.IsNullOrWhiteSpace(ClientId))
            yield return $"{SectionName}:ClientId is empty. Introspection authenticates with it.";

        if (string.IsNullOrWhiteSpace(ClientSecret))
        {
            yield return $"{SectionName}:ClientSecret is empty. The app host supplies it; without it every "
                         + "introspection call is refused as invalid_client, which reads as every token "
                         + "being invalid.";
        }
    }
}

public sealed class DefaultAdminConfig
{
    /// <summary>
    /// Must be the same address Identity seeds its account with — they are one person, and are only one
    /// person if the string matches.
    /// </summary>
    public string Email { get; set; } = string.Empty;
}
