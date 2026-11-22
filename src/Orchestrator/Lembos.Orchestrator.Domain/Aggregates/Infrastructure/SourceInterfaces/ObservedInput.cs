using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;

/// <summary>One input as the module declares it: a Terraform variable, or a chart's top-level value.</summary>
/// <remarks>
/// Its type is cut below <see cref="SourceInterface.MaxTypeDepth"/> when it is recorded. So a chart's deepest values
/// arrive as an object to edit as JSON, and not as a type too deep for one row.
/// </remarks>
public sealed class ObservedInput
{
    public string Name { get; private set; } = null!;

    /// <summary>Its position in the module, so an import keeps the module's order.</summary>
    public int Order { get; private set; }

    public string? TypeSchema { get; private set; }

    /// <summary>Whether the module needs a value: a variable with no default.</summary>
    public bool Required { get; private set; }

    public string? Description { get; private set; }

    /// <summary>What the module uses when nothing is sent, as JSON.</summary>
    public string? DefaultJson { get; private set; }

    // EF Core
    private ObservedInput() { }

    public ObservedInput(string name, int order, string? typeSchema, bool required, string? description, string? defaultJson)
    {
        Name = string.IsNullOrWhiteSpace(name)
            ? throw new OrchestratorDomainException("An observed input needs a name.")
            : name.Trim();
        Order = order;
        TypeSchema = TypeSchemaLocator.Cut(Json(typeSchema, "type"), SourceInterface.MaxTypeDepth);
        Required = required;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        DefaultJson = Json(defaultJson, "default");
    }

    /// <summary>
    /// Whether this is the same row as <paramref name="other"/>, so a batch sent again records nothing new.
    /// </summary>
    internal bool SameAs(ObservedInput other) =>
        Name == other.Name && Order == other.Order && TypeSchema == other.TypeSchema && Required == other.Required
        && Description == other.Description && DefaultJson == other.DefaultJson;

    private string? Json(string? json, string what)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var _ = JsonDocument.Parse(json);
            return json.Trim();
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"'{Name}': the observed {what} is not JSON — {error.Message}");
        }
    }
}

/// <summary>One output as the module declares it: a Terraform <c>output</c> block.</summary>
public sealed class ObservedOutput
{
    public string Name { get; private set; } = null!;

    public int Order { get; private set; }

    public string? TypeSchema { get; private set; }

    public string? Description { get; private set; }

    public bool Sensitive { get; private set; }

    // EF Core
    private ObservedOutput() { }

    public ObservedOutput(string name, int order, string? typeSchema, string? description, bool sensitive)
    {
        Name = string.IsNullOrWhiteSpace(name)
            ? throw new OrchestratorDomainException("An observed output needs a name.")
            : name.Trim();
        Order = order;
        TypeSchema = string.IsNullOrWhiteSpace(typeSchema) ? null : typeSchema.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Sensitive = sensitive;
    }

    /// <summary>
    /// Whether this is the same row as <paramref name="other"/>, so a batch sent again records nothing new.
    /// </summary>
    internal bool SameAs(ObservedOutput other) =>
        Name == other.Name && Order == other.Order && TypeSchema == other.TypeSchema
        && Description == other.Description && Sensitive == other.Sensitive;
}
