using Lembos.Core.Configuration;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Whether this service publishes its health endpoints, and on which listener.
/// </summary>
/// <remarks>
/// A bound section rather than a key read at the point of use, matching <see cref="CorsConfig"/> and every
/// other setting these hosts take: a service's configuration is bound and checked in one pass, and nothing
/// downstream reaches for <c>IConfiguration</c> again.
/// </remarks>
public sealed class HealthChecksConfig : IValidatableConfig
{
    public const string SectionName = "HealthChecks";

    /// <summary>
    /// Whether <c>/health</c> and <c>/alive</c> are mapped. Unset means "on in development, off elsewhere".
    /// </summary>
    /// <remarks>
    /// Nullable on purpose, so that "not set" can be told apart from "set to false". The default is off outside
    /// development, because these endpoints advertise internal dependency state. The opt-in exists because
    /// without one, no deployed environment has anything for a liveness or readiness probe to call.
    /// </remarks>
    public bool? Enabled { get; set; }

    /// <summary>
    /// The management listener: the one port the health endpoints answer on, and the one port that answers
    /// nothing else (see ADR009).
    /// </summary>
    /// <remarks>
    /// Checked against the port the connection arrived on, as each internal listener is, because that is a
    /// property of the socket and the Host header is not. Behind an ingress, the public listener then has no
    /// health endpoint that anybody could read the database's state through. The kubelet probes the pod
    /// directly, so it still has one. Unset serves them on every listener. That is what a host started by the
    /// app host wants: there is no ingress in front of it, and the dashboard probes the one port it has.
    /// </remarks>
    public int? Port { get; set; }

    /// <summary>Whether the endpoints are served at all, given the environment.</summary>
    public bool IsServed(bool isDevelopment) => Port is not null || (Enabled ?? isDevelopment);

    public IEnumerable<string> Validate()
    {
        if (Port is not null && Enabled is false)
        {
            yield return $"{SectionName}:{nameof(Port)} names a management listener and {SectionName}:{nameof(Enabled)} "
                         + "is false. A port is only given to serve the endpoints on it; remove one of the two.";
        }

        if (Port is <= 0 or > 65535)
            yield return $"{SectionName}:{nameof(Port)} is {Port}, which is not a TCP port.";
    }
}
