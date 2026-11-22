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

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Orchestrator))
            yield return $"{SectionName}:Orchestrator is empty. The Portal would have nothing to render.";

        if (string.IsNullOrWhiteSpace(OrchestratorInternal))
            yield return $"{SectionName}:OrchestratorInternal is empty. No page could keep up with what changes.";
    }
}
