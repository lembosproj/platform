using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Reads what this model needs from an input's type: where a member is, which types it admits, and whether it closes
/// the values it may take. It also cuts a type to a depth.
/// </summary>
/// <remarks>
/// Not a schema validator, on purpose. Checking a value against a schema needs a library, which the domain does not
/// take, so that check is a layer out. This walk is here because whether a fixed literal may replace a value read from
/// the environment is a rule of the model. The publish check and the editor both read it, so they always agree.
/// </remarks>
internal static class TypeSchemaLocator
{
    /// <summary>How many local <c>$ref</c> hops are followed before giving up.</summary>
    /// <remarks>A longer chain is a broken schema, and a bound is cheaper than a visited set.</remarks>
    private const int MaxHops = 8;

    /// <summary>
    /// Whether the schema at <paramref name="path"/> closes the values that property may take, with an <c>enum</c> or a
    /// <c>const</c>.
    /// </summary>
    /// <remarks>
    /// A schema this cannot follow is read as open. Otherwise it would allow a literal silently, and the spec would
    /// publish cleanly and be wrong in every environment but the one its author had in mind.
    /// </remarks>
    public static bool ClosesItsValues(JsonObject? root, string path) =>
        root is not null
        && Resolve(Locate(root, path), root) is JsonObject property
        && (property["enum"] is JsonArray { Count: > 0 } || property["const"] is not null);

    /// <summary>
    /// One input's type as a document whose only property is that input. So a path written from the input's name, such
    /// as <c>ingress.host</c>, is found as it would be in a whole contract. Null when the input declares no type.
    /// </summary>
    public static JsonObject? Wrap(string name, string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject type
                ? new JsonObject { ["properties"] = new JsonObject { [name] = type } }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The JSON types that the schema at <paramref name="path"/> admits, from its <c>type</c> keyword. Null when it
    /// names none, which a caller reads as "anything".
    /// </summary>
    public static IReadOnlySet<string>? TypesAt(JsonObject? root, string path) =>
        root is not null && Resolve(Locate(root, path), root) is JsonObject property ? TypesOf(property) : null;

    /// <summary>The types a whole schema admits. Null when it names none or is not a schema.</summary>
    public static IReadOnlySet<string>? TypesOf(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject schema ? TypesOf(schema) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the document describes something at <paramref name="path"/>: a member its type names.</summary>
    /// <remarks>
    /// The member is enough, whatever its own schema says. A member whose <c>$ref</c> points at nothing is still named,
    /// and <see cref="LeafPaths"/> still lists it; answering no here dropped an author's binding at it on re-import.
    /// </remarks>
    public static bool Describes(JsonObject? root, string path) =>
        root is not null && Locate(root, path) is JsonObject;

    /// <summary>
    /// The paths, relative to the input, of the members that values sit at. It walks into each object that names its
    /// members, down to <paramref name="maxDepth"/>. Empty when the input itself takes the value: a scalar, a list, a
    /// map, or an object that names nothing.
    /// </summary>
    public static IReadOnlyList<string> LeafPaths(string? typeSchema, int maxDepth)
    {
        if (Parse(typeSchema) is not { } root)
            return [];

        var leaves = new List<string>();
        Walk(root, root, string.Empty, 1);
        return leaves;

        void Walk(JsonObject schema, JsonObject document, string path, int depth)
        {
            if (depth > maxDepth || Resolve(schema, document)?["properties"] is not JsonObject { Count: > 0 } members)
            {
                if (path.Length > 0)
                    leaves.Add(path);

                return;
            }

            foreach (var (name, member) in members)
            {
                var memberPath = path.Length == 0 ? name : $"{path}.{name}";

                if (member is JsonObject described)
                    Walk(described, document, memberPath, depth + 1);
                else
                    leaves.Add(memberPath);
            }
        }
    }

    /// <summary>
    /// The type with every object or list deeper than <paramref name="maxDepth"/> cut to <c>{"type":"object"}</c> or
    /// <c>{"type":"array"}</c>, keeping its description. The environment and spec forms edit it as JSON, as they
    /// already edit an object they have no fields for.
    /// </summary>
    /// <remarks>A chart's values can nest without limit, and one row's type travels whole to its editor.</remarks>
    public static string? Cut(string? typeSchema, int maxDepth)
    {
        if (Parse(typeSchema) is not { } root)
            return typeSchema;

        Trim(root, 1);
        return root.ToJsonString();

        void Trim(JsonObject schema, int depth)
        {
            foreach (var keyword in new[] { "properties", "additionalProperties", "items" })
            {
                switch (schema[keyword])
                {
                    case JsonObject members when keyword == "properties":
                        foreach (var name in members.Select(member => member.Key).ToList())
                        {
                            if (members[name] is not JsonObject member)
                                continue;

                            if (depth >= maxDepth && (member["properties"] is not null || member["items"] is not null))
                                members[name] = Shallow(member);
                            else
                                Trim(member, depth + 1);
                        }

                        break;

                    case JsonObject nested when depth >= maxDepth:
                        schema[keyword] = Shallow(nested);
                        break;

                    case JsonObject nested:
                        Trim(nested, depth + 1);
                        break;
                }
            }
        }

        static JsonObject Shallow(JsonObject member)
        {
            var shallow = new JsonObject { ["type"] = member["items"] is not null ? "array" : "object" };

            if (member["description"] is { } description)
                shallow["description"] = description.DeepClone();

            return shallow;
        }
    }

    private static JsonObject? Parse(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            return JsonNode.Parse(typeSchema) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether a value of one could be the other: an integer is a number.</summary>
    public static bool Overlap(IReadOnlySet<string> left, IReadOnlySet<string> right) =>
        left.Overlaps(right)
        || (left.Contains("number") && right.Contains("integer"))
        || (left.Contains("integer") && right.Contains("number"));

    private static HashSet<string>? TypesOf(JsonObject schema) => schema["type"] switch
    {
        JsonValue single when single.TryGetValue<string>(out var name) => new HashSet<string>(StringComparer.Ordinal) { name },
        JsonArray many => [.. many.Select(node => node is JsonValue value && value.TryGetValue<string>(out var name) ? name : null)
            .OfType<string>()],
        _ => null
    };

    /// <summary>
    /// The sub-schema a dotted path names. Null when the document stops describing things before the path ends.
    /// </summary>
    private static JsonNode? Locate(JsonObject root, string path)
    {
        JsonNode? node = root;

        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Resolve(node, root) is not JsonObject current
                || current["properties"] is not JsonObject members
                || members[segment] is not { } member)
            {
                return null;
            }

            node = member;
        }

        // An empty path would otherwise hand back the whole document, which is not a property.
        return ReferenceEquals(node, root) ? null : node;
    }

    /// <summary>
    /// Follows a local <c>$ref</c> to what it points at. A property written as <c>{"$ref": "#/$defs/sizeClass"}</c>
    /// describes that definition, not nothing.
    /// </summary>
    /// <remarks>
    /// Local pointers only. A remote one would mean fetching another party's document while someone saves a form.
    /// </remarks>
    private static JsonNode? Resolve(JsonNode? node, JsonObject root)
    {
        for (var hop = 0; hop < MaxHops; hop++)
        {
            if (node is not JsonObject candidate
                || candidate["$ref"] is not JsonValue pointerValue
                || !pointerValue.TryGetValue<string>(out var pointer)
                || !pointer.StartsWith("#/", StringComparison.Ordinal))
            {
                return node;
            }

            JsonNode? target = root;
            foreach (var segment in pointer[2..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (target is not JsonObject members || members[Unescape(segment)] is not { } member)
                    return null;

                target = member;
            }

            node = target;
        }

        return node;
    }

    /// <summary>JSON Pointer's two escapes, in the order the specification requires.</summary>
    private static string Unescape(string segment) => segment.Replace("~1", "/").Replace("~0", "~");
}
