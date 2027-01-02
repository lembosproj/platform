using Lembos.Core.Configuration;

namespace Lembos.Mcp.Server.Configuration;

public sealed class PlatformServicesConfig : IValidatableConfig
{
    public const string SectionName = "PlatformServices";

    /// <summary>The Orchestrator's public API, as a service-discovery name.</summary>
    public string Orchestrator { get; set; } = string.Empty;

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Orchestrator))
            yield return $"{SectionName}:Orchestrator is empty. There is no API for the tools to read.";
    }
}
