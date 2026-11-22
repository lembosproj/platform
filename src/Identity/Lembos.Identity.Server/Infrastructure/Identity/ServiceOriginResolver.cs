using Lembos.ServiceDefaults;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Turns a service-discovery name into the concrete origin a browser will be redirected to.</summary>
/// <remarks>
/// Reads the endpoints the host publishes as configuration rather than using <c>ServiceEndpointResolver</c>. When
/// nothing is published, that resolver makes up a DNS endpoint such as <c>https://portal:0</c>, and a wrong redirect
/// URI fails at the end of a sign-in rather than at startup.
/// </remarks>
internal sealed class ServiceOriginResolver(
    IConfiguration configuration,
    ILogger<ServiceOriginResolver> logger)
{
    public Uri? Resolve(string serviceName)
    {
        var resolved = configuration.ResolveServiceUrl(serviceName);

        // Unchanged means nothing was published for that name — the service is not part of this deployment,
        // or the host declined to inject it.
        if (string.IsNullOrWhiteSpace(resolved) || string.Equals(resolved, serviceName, StringComparison.Ordinal))
        {
            logger.LogWarning("No endpoint is published for service {ServiceName}.", serviceName);
            return null;
        }

        if (!Uri.TryCreate(resolved, UriKind.Absolute, out var uri) || uri.Port is 0)
        {
            logger.LogWarning("Service {ServiceName} resolved to {Resolved}, which is not a usable origin.",
                serviceName, resolved);
            return null;
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority));
    }
}
