using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery;

/// <summary>
/// The values an instance was told to run with, or was found running with, in a form in which two of them can be
/// compared. Workload and environment instances both use it.
/// </summary>
/// <remarks>
/// Values are made canonical when they come in, so comparison is a string equality. Two renderings of the same values
/// differ by key order and whitespace, and comparing them raw would report drift whenever a serialiser changed.
/// </remarks>
public static class ResolvedInputs
{
    /// <summary>
    /// The canonical form of <paramref name="json"/>: object members in name order, no insignificant whitespace. Null
    /// when nothing is resolved, which is a real state, not missing data.
    /// </summary>
    public static string? Canonical(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return Sort(JsonNode.Parse(json))?.ToJsonString();
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"Resolved inputs must be JSON — {error.Message}");
        }
    }

    /// <summary>
    /// Deep-copies into name order. Arrays keep their order, because position carries meaning in a list.
    /// </summary>
    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject members => new JsonObject(
            members
                .OrderBy(member => member.Key, StringComparer.Ordinal)
                .Select(member => KeyValuePair.Create(member.Key, Sort(member.Value?.DeepClone())))),

        JsonArray items => new JsonArray([.. items.Select(item => Sort(item?.DeepClone()))]),

        _ => node?.DeepClone()
    };
}
