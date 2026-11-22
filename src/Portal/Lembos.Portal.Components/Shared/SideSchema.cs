using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// An input's type as one side sees it: only the members that this side provides. A spec form or an environment form
/// then asks only for its own part of an input whose other members are answered by another side or by the blueprint
/// (ADR014).
/// </summary>
/// <remarks>
/// Take <c>image</c>, with a closed repository and tag and a <c>pullPolicy</c> that the spec provides. On the spec
/// form it is a field for <c>pullPolicy</c> alone. What the form writes is still the input, as an object of those
/// members, and the server judges it member by member.
/// </remarks>
public static class SideSchema
{
    /// <param name="bindings">
    /// Every bound place of the input, relative to the input, and the side that provides it, if any.
    /// </param>
    /// <param name="side">An <c>InputProvider</c>: <c>Spec</c> or <c>Environment</c>.</param>
    public static string? For(string? typeSchema, IReadOnlyCollection<(string Path, string? Provider)> bindings, string side)
    {
        if (bindings.Any(binding => binding.Path.Length == 0) || string.IsNullOrWhiteSpace(typeSchema))
            return typeSchema;

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject root
                ? Prune(root, string.Empty, bindings, side).ToJsonString()
                : typeSchema;
        }
        catch (JsonException)
        {
            return typeSchema;
        }
    }

    private static JsonObject Prune(
        JsonObject schema,
        string path,
        IReadOnlyCollection<(string Path, string? Provider)> bindings,
        string side)
    {
        var copy = (JsonObject)schema.DeepClone();

        if (schema["properties"] is not JsonObject properties)
            return copy;

        var kept = new JsonObject();

        foreach (var (key, node) in properties)
        {
            var memberPath = path.Length == 0 ? key : $"{path}.{key}";

            if (bindings.FirstOrDefault(binding => binding.Path == memberPath) is { Path: not null } bound)
            {
                if (bound.Provider == side)
                    kept[key] = node?.DeepClone();

                continue;
            }

            if (node is JsonObject member
                && bindings.Any(binding => binding.Path.StartsWith($"{memberPath}.", StringComparison.Ordinal))
                && Prune(member, memberPath, bindings, side) is { } pruned
                && pruned["properties"] is JsonObject { Count: > 0 })
            {
                kept[key] = pruned;
            }
        }

        copy["properties"] = kept;

        if (copy["required"] is JsonArray required)
        {
            copy["required"] = new JsonArray([
                .. required
                    .Select(name => name?.ToString())
                    .Where(name => name is not null && kept.ContainsKey(name))
                    .Select(name => (JsonNode?)JsonValue.Create(name))
            ]);
        }

        return copy;
    }
}
