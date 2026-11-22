namespace Lembos.Orchestrator.Api.Configuration;

/// <summary>
/// The listener the platform's own machines reach the internal schema on (ADR009).
/// </summary>
/// <remarks>
/// Modelled on Identity's internal listener. The port is a guard, and a value that failed to arrive would silently
/// remove that guard.
/// </remarks>
internal sealed class InternalListenerConfig
{
    public const string SectionName = "Internal";

    /// <summary>The port the internal schema answers on, supplied by the app host or the chart.</summary>
    /// <remarks>
    /// Null means no listener gate: each schema answers on every listener. The caller rule still holds: a machine's
    /// token is served only on the internal schema, and no other token is served there. So what is lost is the
    /// network boundary, not the authorization. A host composed without the platform contract, such as a test or the
    /// schema export, has one listener and nothing to gate.
    /// </remarks>
    public int? Port { get; set; }
}
