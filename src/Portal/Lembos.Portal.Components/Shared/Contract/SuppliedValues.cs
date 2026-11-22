using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>Supplied values as the contract tables read them.</summary>
public static class SuppliedValues
{
    /// <summary>
    /// What a version or a slot supplies, as one JSON object by input name. A literal is written as its value, and
    /// anything else as the expression it was written as. So the contract tables read it place by place, the same way
    /// they read a resolution.
    /// </summary>
    public static string? Json(IReadOnlyList<IInputValueFields>? values)
    {
        if (values is not { Count: > 0 })
            return null;

        var supplied = new System.Text.Json.Nodes.JsonObject();

        foreach (var value in values)
        {
            System.Text.Json.Nodes.JsonNode? node = null;

            if (value.LiteralJson() is { Length: > 0 } json)
            {
                try
                {
                    node = System.Text.Json.Nodes.JsonNode.Parse(json);
                }
                catch (System.Text.Json.JsonException)
                {
                    node = System.Text.Json.Nodes.JsonValue.Create(json);
                }
            }

            Place(supplied, value.Name, node ?? System.Text.Json.Nodes.JsonValue.Create(Describe(value)));
        }

        return supplied.ToJsonString();
    }

    /// <summary>
    /// Writes a value at its name. A dotted name goes into the object it is a member of, as the resolver places it. So
    /// <c>image.pullPolicy</c> is read on the pullPolicy row, and a map's quoted key, <c>nodeSelector["kubernetes.io/os"]</c>,
    /// is one key. An item stays on its member's key, <c>ports[0]</c>, as the tables read it.
    /// </summary>
    private static void Place(System.Text.Json.Nodes.JsonObject root, string name, System.Text.Json.Nodes.JsonNode value)
    {
        var segments = new List<string>();

        foreach (var segment in ValueName.Parse(name))
        {
            if (segment.Index is { } index && segments.Count > 0)
                segments[^1] += $"[{index}]";
            else
                segments.Add(segment.Member ?? $"[{segment.Index}]");
        }

        if (segments.Count == 0)
            return;

        var parent = root;

        foreach (var segment in segments[..^1])
        {
            if (parent[segment] is not System.Text.Json.Nodes.JsonObject child)
            {
                child = [];
                parent[segment] = child;
            }

            parent = child;
        }

        parent[segments[^1]] = value;
    }

    // As its author wrote it — a reference in the form it was written, which is what an author reads back.
    private static string Describe(IInputValueFields value) => value.Expression.Written;
}
