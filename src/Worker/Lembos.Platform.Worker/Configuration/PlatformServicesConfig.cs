using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Configuration;

/// <remarks>
/// The values are service-discovery names rather than origins, so they work under the app host, in CI and behind an
/// ingress. The section is not <c>Services</c>, because service discovery owns that section: the app host writes
/// <c>services:{name}:{scheme}:0</c> there for every <c>WithReference</c>, and strict binding would refuse each of
/// those keys as an unknown property.
/// </remarks>
public sealed class PlatformServicesConfig : IValidatableConfig
{
    public const string SectionName = "PlatformServices";

    /// <summary>
    /// The Orchestrator's internal listener, a named endpoint such as <c>https://_internal.orchestrator</c>.
    /// </summary>
    /// <remarks>
    /// The internal schema, which is all the Worker calls, answers only on that port (ADR009). The public listener
    /// returns 404 for every call, and it would refuse the Worker's token anyway (ADR006).
    /// </remarks>
    public string OrchestratorInternal { get; set; } = string.Empty;

    /// <summary>
    /// The Identity Server's management listener, which is not published. It is a named endpoint such as
    /// <c>https://_internal.identity</c>.
    /// </summary>
    /// <remarks>
    /// The account endpoints answer only on that port. The public origin returns 404, which looks like a missing route
    /// rather than a wrong address.
    /// </remarks>
    public string IdentityInternal { get; set; } = string.Empty;

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(OrchestratorInternal))
            yield return $"{SectionName}:OrchestratorInternal is empty. No run, sync or notification could reach the Orchestrator.";

        if (string.IsNullOrWhiteSpace(IdentityInternal))
            yield return $"{SectionName}:IdentityInternal is empty. No account could be provisioned.";
    }
}
