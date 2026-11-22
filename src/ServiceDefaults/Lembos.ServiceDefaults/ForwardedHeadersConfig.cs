using System.Net;
using Lembos.Core.Configuration;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Which sources a service takes a reverse proxy's forwarded headers from.
/// </summary>
/// <remarks>
/// The headers rewrite the request's scheme, host and client address. So a source that a service takes them from
/// can claim to be anyone. That covers the address Identity rate-limits by, the client address an audit entry
/// records, and the origin OpenIddict derives where no issuer is configured. Trusting every address is wrong even
/// though a proxy's address is not known at build time, because it is known at deployment time. A cluster network
/// is not a trust boundary. Every pod on it reaches the services' listeners, and a pod that wrote its own
/// <c>X-Forwarded-For</c> would get a fresh rate-limit budget per request.
/// <para>
/// Empty keeps the framework's default, the loopback address, which is where the app host's gateway connects
/// from. Outside Development a host refuses to start on an empty section (see <c>AddHeadersForwarding</c>). With
/// the loopback default, the ingress's headers would be ignored and every <c>/connect</c> request refused as plain
/// HTTP. That failure looks like a broken grant rather than a missing setting.
/// </para>
/// </remarks>
public sealed class ForwardedHeadersConfig : IValidatableConfig
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>
    /// Networks the proxy connects from, in CIDR notation: the pod CIDR the ingress controller runs in.
    /// </summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>Addresses the proxy connects from, where it has fixed ones.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>
    /// Whether forwarded headers are taken from every source.
    /// </summary>
    /// <remarks>
    /// Set explicitly, like the CORS wildcard, rather than implied by empty lists. It is a decision, and a
    /// setting somebody can search for. It is right only where network policies already let nothing but the
    /// proxy reach the listener.
    /// </remarks>
    public bool TrustAnySource { get; set; }

    /// <summary>Whether the section says anything at all.</summary>
    public bool IsConfigured => TrustAnySource || KnownNetworks.Count > 0 || KnownProxies.Count > 0;

    public IEnumerable<string> Validate()
    {
        // Refused rather than ranked: a deployment that names networks and also trusts everyone believes one of
        // the two is in force, and whichever wins is the one it did not mean.
        if (TrustAnySource && (KnownNetworks.Count > 0 || KnownProxies.Count > 0))
        {
            yield return $"{SectionName}:TrustAnySource is set beside {SectionName}:KnownNetworks or "
                         + $"{SectionName}:KnownProxies. Name the sources, or trust any — not both.";
        }

        foreach (var network in KnownNetworks)
        {
            if (!IPNetwork.TryParse(network, out _))
            {
                yield return $"{SectionName}:KnownNetworks has '{network}', which is not a network in CIDR "
                             + "notation (10.42.0.0/16).";
            }
        }

        foreach (var proxy in KnownProxies)
        {
            if (!IPAddress.TryParse(proxy, out _))
                yield return $"{SectionName}:KnownProxies has '{proxy}', which is not an IP address.";
        }
    }
}
