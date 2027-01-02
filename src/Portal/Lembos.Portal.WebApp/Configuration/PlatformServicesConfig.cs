using Lembos.Core.Configuration;

namespace Lembos.Portal.WebApp.Configuration;

/// <summary>
/// The services this Portal calls, as service-discovery names.
/// </summary>
/// <remarks>
/// Not section <c>Services</c>: service discovery owns it, and the app host writes an entry there for every
/// <c>WithReference</c>, which strict binding refuses as unknown properties. The Worker uses the same section name.
/// </remarks>
public sealed class PlatformServicesConfig : IValidatableConfig
{
    public const string SectionName = "PlatformServices";

    /// <summary>The Orchestrator's GraphQL surface — the only API the Portal talks to.</summary>
    public string Orchestrator { get; set; } = string.Empty;

    /// <summary>
    /// The Orchestrator's internal listener, where the Portal's watcher holds its subscriptions (ADR009).
    /// </summary>
    /// <remarks>
    /// A named endpoint (<c>https://_internal.orchestrator</c>). The internal schema answers only on that port, and
    /// only the watcher may be served there (ADR006). Pages read and write as their person on
    /// <see cref="Orchestrator"/>.
    /// </remarks>
    public string OrchestratorInternal { get; set; } = string.Empty;

    /// <summary>
    /// The Orchestrator's public origin, where a person's own tools reach the API. The Platform API page shows it.
    /// </summary>
    /// <remarks>
    /// Not what the Portal calls, which is <see cref="Orchestrator"/> inside the cluster. Optional: without it the page
    /// says where to find it instead.
    /// </remarks>
    public string? OrchestratorPublic { get; set; }

    /// <summary>
    /// The MCP server's public origin, where a person's AI tool connects. The Platform API page shows it. Optional:
    /// without it the page says nothing of AI tools.
    /// </summary>
    public string? McpPublic { get; set; }

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Orchestrator))
            yield return $"{SectionName}:Orchestrator is empty. The Portal would have nothing to render.";

        if (string.IsNullOrWhiteSpace(OrchestratorInternal))
            yield return $"{SectionName}:OrchestratorInternal is empty. No page could keep up with what changes.";
    }
}
