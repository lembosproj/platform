using System.Text.Json;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// One value an environment publishes for whatever runs on it. A blueprint reads it as
/// <c>environment.outputs.{name}</c>: an ingress domain, a database mode, a registry.
/// </summary>
/// <remarks>
/// It is a shared vocabulary. A blueprint references a name that each environment defines once, instead of asking
/// every environment for a parameter: N + M definitions, not N × M. This is the declared half of
/// <c>environment.outputs.*</c> (ADR014).
/// </remarks>
public sealed record EnvironmentOutput
{
    /// <summary>
    /// The name a blueprint writes after <c>environment.outputs.</c>. It is a single segment, because the reference
    /// grammar takes one key, not a path.
    /// </summary>
    public string Name { get; }

    /// <summary>The value as JSON, so an output can also be a boolean flag or a list of regions.</summary>
    public string Json { get; }

    /// <summary>
    /// Whether this value must not be shown on a screen somebody else can see.
    /// </summary>
    /// <remarks>
    /// The module author's judgement, carried from Terraform's <c>output -json</c> and not guessed from the name. A
    /// guess is wrong both ways: it masks <c>key_arn</c>, a public identifier, and shows a token output called
    /// <c>bootstrap</c>. It changes only how a value is shown. A credential still belongs in the vault, with a
    /// reference here.
    /// </remarks>
    public bool Sensitive { get; }

    public EnvironmentOutput(string name, string json, bool sensitive = false)
    {
        Name = ValidateName(name);
        Sensitive = sensitive;

        if (string.IsNullOrWhiteSpace(json))
            throw new OrchestratorDomainException($"'{Name}': an environment output cannot be empty.");

        try
        {
            using var _ = JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"'{Name}': the value is not JSON — {error.Message}");
        }

        Json = json;
    }

    /// <summary>
    /// Validates a name without requiring a value, for the places that carry only the key — a
    /// realisation output arriving from a provision, or a compatibility comparison.
    /// </summary>
    public static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("An environment output requires a name.");

        var trimmed = name.Trim();

        if (trimmed.Contains('.'))
        {
            throw new OrchestratorDomainException(
                $"'{trimmed}' is not a usable name — 'environment.outputs.' takes a single key, not " +
                "a path, so a name with a dot in it could be defined and never referenced.");
        }

        return trimmed;
    }

    /// <remarks>Masked, because this reaches logs and exception messages.</remarks>
    public override string ToString() => $"{Name}={(Sensitive ? "[sensitive]" : Json)}";
}
