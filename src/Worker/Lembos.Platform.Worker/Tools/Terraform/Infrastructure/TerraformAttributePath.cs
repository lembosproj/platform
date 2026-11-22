using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// An attribute as <c>ignore_changes</c> names it, walked into a resource's values as <c>show -json</c> renders them:
/// <c>desired_capacity</c>, <c>tags_all["team"]</c>, <c>ebs_block_device[0].volume_size</c>.
/// </summary>
/// <remarks>
/// A number in brackets is an item of a list, or a key of a map when the value is a map, because Terraform accepts
/// <c>[0]</c> on either. A value that the steps do not reach counts as null on that side, so a key that was added or
/// taken away reads as a change.
/// </remarks>
internal static class TerraformAttributePath
{
    /// <summary>One step into a value: a member by name or key, or an item by index.</summary>
    internal readonly record struct Step(string? Member, int? Index)
    {
        /// <summary>The name a step takes in a map: its member, or its index written as a key.</summary>
        public string Key => Member ?? Index!.Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The steps of <paramref name="path"/>, with its attribute's name first. It is empty when the path cannot be read.
    /// </summary>
    public static IReadOnlyList<Step> Steps(string path)
    {
        List<Step> steps = [];
        var at = 0;

        while (at < path.Length)
        {
            switch (path[at])
            {
                case '.':
                    at++;
                    break;

                case '[' when at + 1 < path.Length && path[at + 1] == '"':
                    var key = new StringBuilder();
                    at += 2;

                    while (at < path.Length && path[at] != '"')
                    {
                        if (path[at] == '\\' && at + 1 < path.Length)
                            at++;

                        key.Append(path[at]);
                        at++;
                    }

                    steps.Add(new Step(key.ToString(), null));
                    at += 2;
                    break;

                case '[':
                    var close = path.IndexOf(']', at);

                    if (close < 0 || !int.TryParse(path[(at + 1)..close], CultureInfo.InvariantCulture, out var index))
                        return [];

                    steps.Add(new Step(null, index));
                    at = close + 1;
                    break;

                default:
                    var end = at;

                    while (end < path.Length && path[end] is not ('.' or '['))
                        end++;

                    steps.Add(new Step(path[at..end], null));
                    at = end;
                    break;
            }
        }

        return steps is [{ Member: not null }, ..] ? steps : [];
    }

    /// <summary>
    /// Whether both sides hold the same value at <paramref name="steps"/>. A missing value on either side counts as
    /// null.
    /// </summary>
    public static bool SameAt(
        Dictionary<string, JsonElement> before, Dictionary<string, JsonElement> after, IReadOnlyList<Step> steps) =>
        (At(before, steps), At(after, steps)) switch
        {
            (null or { ValueKind: JsonValueKind.Null }, null or { ValueKind: JsonValueKind.Null }) => true,
            ({ } left, { } right) => JsonElement.DeepEquals(left, right),
            _ => false
        };

    /// <summary>
    /// A copy of one side with the value at each of <paramref name="paths"/> taken out, when there is one.
    /// </summary>
    public static Dictionary<string, JsonElement> Without(
        Dictionary<string, JsonElement> side, IEnumerable<IReadOnlyList<Step>> paths)
    {
        var copy = new Dictionary<string, JsonElement>(side, StringComparer.Ordinal);

        foreach (var steps in paths)
        {
            var name = steps[0].Key;

            if (!copy.TryGetValue(name, out var value))
                continue;

            if (steps.Count == 1)
            {
                copy.Remove(name);
                continue;
            }

            if (JsonNode.Parse(value.GetRawText()) is not { } node)
                continue;

            Remove(node, steps);
            copy[name] = JsonSerializer.SerializeToElement(node);
        }

        return copy;
    }

    private static JsonElement? At(Dictionary<string, JsonElement> side, IReadOnlyList<Step> steps)
    {
        if (!side.TryGetValue(steps[0].Key, out var value))
            return null;

        for (var at = 1; at < steps.Count; at++)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when value.TryGetProperty(steps[at].Key, out var member):
                    value = member;
                    break;
                case JsonValueKind.Array when steps[at].Index is { } index && index < value.GetArrayLength():
                    value = value[index];
                    break;
                default:
                    return null;
            }
        }

        return value;
    }

    /// <summary>
    /// Takes the value at <paramref name="steps"/> out of the attribute that <paramref name="node"/> holds. The walk
    /// starts after the first step, which names the attribute.
    /// </summary>
    private static void Remove(JsonNode node, IReadOnlyList<Step> steps)
    {
        var parent = node;

        for (var at = 1; at < steps.Count - 1; at++)
        {
            parent = Child(parent, steps[at]);

            if (parent is null)
                return;
        }

        switch (parent)
        {
            case JsonObject members:
                members.Remove(steps[^1].Key);
                break;
            case JsonArray items when steps[^1].Index is { } index && index < items.Count:
                items.RemoveAt(index);
                break;
        }
    }

    private static JsonNode? Child(JsonNode node, Step step) => node switch
    {
        JsonObject members => members[step.Key],
        JsonArray items when step.Index is { } index && index < items.Count => items[index],
        _ => null
    };
}
