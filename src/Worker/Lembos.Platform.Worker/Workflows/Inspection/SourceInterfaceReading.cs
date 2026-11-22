namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>One input as a module declares it.</summary>
/// <param name="TypeSchema">A JSON Schema fragment for the input alone, or null where the module says "any".</param>
/// <param name="Default">What the module uses when nothing is sent, as JSON; null where it declares none.</param>
public sealed record DiscoveredInput(
    string Name,
    string? TypeSchema,
    bool Required,
    string? Description,
    string? Default);

public sealed record DiscoveredOutput(string Name, string? TypeSchema, string? Description, bool Sensitive);

/// <summary>A provider configuration a module needs from its caller, by local name and, if several, alias.</summary>
/// <param name="Source">As declared, such as <c>hashicorp/aws</c>, or as Terraform implies it from the name.</param>
/// <param name="ConfiguredByModule">Whether the module has a <c>provider</c> block of its own for it.</param>
public sealed record DiscoveredProvider(string LocalName, string Source, string? Alias, bool ConfiguredByModule = false);

/// <summary>What a module takes and returns, in the order it declares them, and the providers it needs.</summary>
/// <param name="PublishesOutputs">Whether the tool reports outputs of its own: Terraform's does, Helm's never.</param>
/// <param name="Providers">None for a chart, which reaches only its cluster.</param>
public sealed record SourceInterfaceReading(
    IReadOnlyList<DiscoveredInput> Inputs,
    IReadOnlyList<DiscoveredOutput> Outputs,
    bool PublishesOutputs,
    IReadOnlyList<DiscoveredProvider> Providers);

/// <summary>A module whose interface cannot be read: a file that does not parse, a schema not JSON.</summary>
public sealed class SourceInterfaceException(string message, Exception? inner = null) : Exception(message, inner);
