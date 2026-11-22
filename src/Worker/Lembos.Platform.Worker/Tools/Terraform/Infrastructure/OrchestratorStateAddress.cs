using System.Net;
using Lembos.Platform.Worker.Configuration;
using Microsoft.Extensions.ServiceDiscovery;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// The address at which a step's tool reaches the state that the platform keeps for its work. It is the Orchestrator's
/// internal listener, as an address that a process outside this one can connect to.
/// </summary>
/// <remarks>
/// The Orchestrator is configured as a service-discovery name (<c>https://_internal.orchestrator</c>). This worker's
/// own clients resolve that name, but Terraform cannot. So Terraform is given what the name resolves to now. A name
/// that is already a host — a chart's service address — resolves to itself.
/// </remarks>
internal sealed class OrchestratorStateAddress(PlatformServicesConfig services, ServiceEndpointResolver resolver)
{
    /// <summary>Where the state at <paramref name="address"/> is read, written and locked.</summary>
    public async Task<Uri> ForAsync(string address, CancellationToken ct)
    {
        var configured = new Uri(services.OrchestratorInternal);
        var origin = configured;

        var source = await resolver.GetEndpointsAsync(services.OrchestratorInternal, ct);

        foreach (var endpoint in source.Endpoints)
        {
            Uri? resolved = endpoint.EndPoint switch
            {
                UriEndPoint uri => uri.Uri,
                DnsEndPoint dns => new UriBuilder(configured.Scheme, dns.Host, dns.Port).Uri,
                IPEndPoint ip => new UriBuilder(configured.Scheme, ip.Address.ToString(), ip.Port).Uri,
                _ => null
            };

            if (resolved is not null)
            {
                origin = resolved;
                break;
            }
        }

        return new Uri(origin, $"/state/{address}");
    }
}
