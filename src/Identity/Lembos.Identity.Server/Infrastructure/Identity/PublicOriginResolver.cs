using Lembos.Identity.Server.Configuration;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>The origin a person's browser reaches this server on.</summary>
/// <remarks>
/// An invitation link is built on the admin surface, whose request describes the private listener, so the request
/// cannot give it. The configured issuer wins when there is one, because behind a proxy only configuration knows the
/// public host. Otherwise the bound addresses are used, minus the internal listener.
/// </remarks>
internal sealed class PublicOriginResolver(
    IServer server,
    IdentityServerConfig configuration,
    ILogger<PublicOriginResolver> logger)
{
    public Uri Resolve()
    {
        if (!string.IsNullOrWhiteSpace(configuration.OpenIdConnect.Issuer)
            && Uri.TryCreate(configuration.OpenIdConnect.Issuer, UriKind.Absolute, out var issuer))
        {
            return new Uri(issuer.GetLeftPart(UriPartial.Authority));
        }

        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];

        var candidates = addresses
            .Select(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null)
            .Where(uri => uri is not null && uri.Port != configuration.Internal.Port)
            .Select(uri => uri!)
            // HTTPS first: both are usually bound, and a confirmation token should not travel over the other.
            .OrderByDescending(uri => uri.Scheme == Uri.UriSchemeHttps)
            .ToList();

        if (candidates.Count is 0)
        {
            throw new InvalidOperationException(
                "This server has no public address to build an invitation link from. Set "
                + "OpenIdConnect:Issuer when the public host differs from the one this process binds.");
        }

        var origin = new Uri(candidates[0].GetLeftPart(UriPartial.Authority));

        logger.LogDebug("Resolved {Origin} as this server's public origin.", origin);

        return origin;
    }
}
