using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>What an author declares for an output: the fields a row is written from.</summary>
/// <param name="Source">
/// Where it comes from. Null for an output that the tool publishes itself and does not mark sensitive.
/// </param>
public sealed record OutputDeclaration(
    string Name,
    string? TypeSchema = null,
    string? Description = null,
    OutputSource? Source = null);

/// <summary>
/// One output a blueprint version promises: what a dependent reads from it by name, and where its value comes from
/// (ADR014).
/// </summary>
/// <remarks>
/// A row, so a misspelt reference is refused when it is written. Whether its source fits the tool is checked when it is
/// written, and again at publish, because a draft may still change its tool. Storage reads it back through its one
/// constructor, which checks every rule again.
/// </remarks>
public sealed partial record OutputDefinition
{
    /// <param name="source">
    /// Where it comes from. Null for an output that the tool publishes itself and does not mark sensitive.
    /// </param>
    public OutputDefinition(
        string name,
        string? typeSchema = null,
        string? description = null,
        OutputSource? source = null)
    {
        Name = NormalizeName(name);
        TypeSchema = ReadTypeSchema(Name, typeSchema);
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Source = source ?? new OwnOutput(sensitive: false);
    }

    public static OutputDefinition From(OutputDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);

        return new OutputDefinition(declaration.Name, declaration.TypeSchema, declaration.Description, declaration.Source);
    }

    public string Name { get; }

    public string? TypeSchema { get; }

    public string? Description { get; }

    public OutputSource Source { get; }

    /// <summary>It resolves to a secret reference, never to a value, as its source says.</summary>
    public bool Sensitive => Source.Sensitive;

    /// <summary>What the content hash reads of it. The version says where it is listed.</summary>
    public override string ToString() => $"{Name}:{Source.Type}:{Sensitive}:{TypeSchema ?? "-"}:{Written(Source)}";

    private static string Written(OutputSource source) => source switch
    {
        ReferenceOutput reference => reference.Reference.ToString(),
        TemplateOutput template => template.Text,
        SecretOutput secret => secret.ToString(),
        ExtractOutput extract => extract.ToString(),
        _ => "-"
    };

    internal static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;

        if (!NamePattern().IsMatch(trimmed))
        {
            throw new OrchestratorDomainException(
                $"'{trimmed}' is not an output name. Use letters, digits, '_' and '-', starting with a letter or '_'.");
        }

        return trimmed;
    }

    private static string? ReadTypeSchema(string name, string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject
                ? typeSchema.Trim()
                : throw new OrchestratorDomainException($"'{name}': a type is a JSON Schema object.");
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"'{name}': the type is not JSON — {error.Message}");
        }
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]{0,255}$")]
    private static partial Regex NamePattern();
}
