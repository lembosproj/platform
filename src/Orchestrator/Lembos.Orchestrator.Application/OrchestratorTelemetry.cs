using System.Diagnostics;

namespace Lembos.Orchestrator.Application;

/// <summary>
/// The Orchestrator's single activity source.
/// </summary>
/// <remarks>
/// It is non-generic on purpose. A <c>static readonly</c> field on a generic type exists once per
/// <em>instantiation</em>. Declaring it on the behavior would create one source per closed generic: one object per
/// request type, all with the same name. A host subscription might then not see the source that a given request used.
/// </remarks>
public static class OrchestratorTelemetry
{
    /// <summary>
    /// The name a host subscribes to. It is named for the assembly, not per request type, so enabling Orchestrator
    /// tracing takes one line, not one line per request.
    /// </summary>
    public const string SourceName = "Lembos.Orchestrator";

    public static readonly ActivitySource Source = new(SourceName);
}
