using System.Text.Json;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// What an environment blueprint version answers for an output name it no longer publishes: a literal, or another
/// output it does (ADR014).
/// </summary>
/// <remarks>
/// It belongs to the environment blueprint version, not to the reader or to a level (see ADR014). It is read only
/// where nothing else answers the name, and it is never recorded as an apply's output.
/// </remarks>
public sealed record OutputFallback
{
    public string Name { get; }

    public string? LiteralJson { get; }

    /// <summary>The output, of either level, that this reads. Null for a literal.</summary>
    public string? ReadsOutput { get; }

    private OutputFallback(string name, string? literalJson, string? readsOutput)
    {
        Name = OutputDefinition.NormalizeName(name);
        LiteralJson = literalJson;
        ReadsOutput = readsOutput;
    }

    /// <summary>
    /// A fallback as an author writes it: <c>outputs.&lt;name&gt;</c> for another output the version publishes, or a
    /// JSON literal.
    /// </summary>
    public static OutputFallback Parse(string name, string written)
    {
        var trimmed = written?.Trim() ?? string.Empty;
        var prefix = $"{ValueVocabulary.OutputsRoot}.";

        if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
        {
            var reads = OutputDefinition.NormalizeName(trimmed[prefix.Length..]);

            if (string.Equals(reads, name?.Trim(), StringComparison.Ordinal))
                throw new OrchestratorDomainException($"'{reads}' cannot fall back to itself.");

            return new OutputFallback(name!, null, reads);
        }

        if (trimmed.Length == 0)
        {
            throw new OrchestratorDomainException(
                $"'{name?.Trim()}': a fallback is a literal or {prefix}<name>, and this is empty.");
        }

        try
        {
            using var _ = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            throw new OrchestratorDomainException(
                $"'{name?.Trim()}': '{trimmed}' is neither {prefix}<name> nor a JSON literal. A string is written "
                + "in quotes.");
        }

        return new OutputFallback(name!, trimmed, null);
    }

    /// <summary>As an author writes it.</summary>
    public string Written => ReadsOutput is { } reads ? $"{ValueVocabulary.OutputsRoot}.{reads}" : LiteralJson!;

    /// <summary>
    /// The value this gives against what the environment publishes. Null when it reads an output that nothing
    /// published either.
    /// </summary>
    public string? Answer(IReadOnlyDictionary<string, string> published) =>
        ReadsOutput is { } reads ? published.GetValueOrDefault(reads) : LiteralJson;

    public override string ToString() => $"{Name}={Written}";
}
