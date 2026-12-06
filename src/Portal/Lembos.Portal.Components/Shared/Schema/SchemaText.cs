using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Delivery;

namespace Lembos.Portal.Components.Shared.Schema;

/// <summary>
/// How a JSON Schema type and a JSON value are worded wherever the Portal shows one. Every table, sheet and editor
/// uses the same wording, so a set, a map or a tuple is written the same way on every page.
/// </summary>
public static class SchemaText
{
    /// <summary>
    /// The type in JSON Schema's words: <c>string</c>, <c>enum: small, medium, large</c>, <c>array of string</c>.
    /// </summary>
    public static string TypeOf(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return "any";

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject type ? Describe(type) : "any";
        }
        catch (JsonException)
        {
            return "any";
        }
    }

    /// <summary>A JSON value short enough for a table cell.</summary>
    public static string Brief(string? json, int max = 48)
    {
        if (string.IsNullOrWhiteSpace(json))
            return "—";

        var compact = json.ReplaceLineEndings(" ").Trim();
        return compact.Length <= max ? compact : $"{compact[..(max - 1)]}…";
    }

    /// <summary>
    /// The value at <paramref name="path"/> under <paramref name="name"/> in a JSON object of values, as JSON. The
    /// path is dotted, and empty for the whole value. Null where the object holds nothing there.
    /// </summary>
    public static string? ValueAt(string? json, string name, string path)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            JsonNode? node = JsonNode.Parse(json) is JsonObject values ? values[name] : null;

            // An item of a list is a segment of its own, `[1]`, so a member of the second port is `[1].port`; a map's key
            // with a dot is quoted, `["kubernetes.io/os"]` (ValueName).
            foreach (var segment in ValueName.Parse(path))
            {
                node = node switch
                {
                    JsonArray items when segment.Index is { } index => index >= 0 && index < items.Count ? items[index] : null,
                    JsonObject member when segment.Member is { } key => member[key],
                    _ => null
                };
            }

            return node?.ToJsonString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Annotation (ADR018): the elements of an <c>any</c> collection are converted to one type. JSON Schema has no
    /// keyword for this.
    /// </summary>
    public const string UniformKeyword = "x-lembos-uniform";

    /// <summary>Annotation (ADR018): the messages of the checks the module itself makes at plan.</summary>
    public const string ValidationsKeyword = "x-lembos-validations";

    private static string Describe(JsonObject type)
    {
        // A kind or null reads as the kind, then "or null": a list of strings that may be null is "array of string or null".
        if (type["type"] is JsonArray { Count: 2 } orNull
            && orNull.Any(member => member?.ToString() == "null")
            && orNull.FirstOrDefault(member => member?.ToString() != "null") is JsonValue kind)
        {
            var single = (JsonObject)type.DeepClone();
            single["type"] = kind.DeepClone();
            return $"{Describe(single)} or null";
        }

        if (type["enum"] is JsonArray { Count: > 0 } values)
            return $"enum: {string.Join(", ", values.Select(value => value?.ToJsonString().Trim('"')))}";

        var name = type["type"] switch
        {
            JsonValue value when value.TryGetValue<string>(out var single) => single,
            JsonArray union => string.Join(" or ", union.Select(member => member?.ToString())),
            _ => type["properties"] is JsonObject ? "object" : "any"
        };

        // A map — an object whose keys are the author's, each value of one type — is said as one, since "object"
        // promises members a reader would look for and find none of.
        if (name is "object" or "any" && type["properties"] is null && type["additionalProperties"] is JsonObject valueType)
            return $"map of {Describe(valueType)}";

        if (name == "array" && type["prefixItems"] is JsonArray positions)
            return $"tuple of {string.Join(", ", positions.Select(position => position is JsonObject member ? Describe(member) : "any"))}";

        // Unique items are a set — Terraform's set(T), which is what a reader recognises.
        var collection = name == "array" && type["uniqueItems"] is JsonValue unique && unique.TryGetValue<bool>(out var isSet) && isSet
            ? "set"
            : name;

        if (collection is "array" or "set" && type["items"] is JsonObject items)
            return $"{collection} of {Describe(items)}";

        return type[UniformKeyword] is JsonValue uniform && uniform.TryGetValue<bool>(out var isUniform) && isUniform
            ? $"{(collection == "object" ? "map" : collection)} of one type"
            : collection;
    }

    /// <summary>
    /// Whether a type is a map, with keys that the author names and values of one type, rather than an object of
    /// members.
    /// </summary>
    public static bool IsMap(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return false;

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject type
                   && type["properties"] is null
                   && type["additionalProperties"] is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A map's value type, as <see cref="TypeOf"/> words it. "any" where the map declares none.</summary>
    public static string MapValueType(string? typeSchema)
    {
        try
        {
            return typeSchema is not null && JsonNode.Parse(typeSchema)?["additionalProperties"] is JsonObject values
                ? Describe(values)
                : "any";
        }
        catch (JsonException)
        {
            return "any";
        }
    }

    /// <summary>
    /// A type as a cell shows it. A collection is shown by its kind alone — <c>map</c>, <c>array</c>, <c>set</c>,
    /// <c>tuple</c> — and an enum as <c>enum</c>. What the type holds, or the values it takes, is shown on hover. A
    /// row's entries and items show their own types, and an editor offers the values, so repeating either beside the
    /// type is noise.
    /// </summary>
    public static string BriefTypeOf(string? schema) => Brief(TypeOf(schema));

    /// <summary><see cref="BriefTypeOf"/>, for a type that is already in words.</summary>
    public static string Brief(string type)
    {
        foreach (var collection in Collections)
        {
            if (type.StartsWith($"{collection} of ", StringComparison.Ordinal))
                return collection;
        }

        return type.IndexOf("enum:", StringComparison.Ordinal) is var at and >= 0 ? type[..at] + "enum" : type;
    }

    /// <summary>The kinds whose wording says that they hold another type: "map of string", "set of number".</summary>
    private static readonly string[] Collections = ["map", "array", "set", "tuple"];

    /// <summary>
    /// Whether a value of type <paramref name="offered"/> may be used where <paramref name="wanted"/> is asked for.
    /// They are compared by their JSON types, and an integer may be used for a number. Where either one names no type,
    /// it fits anything, because nothing says otherwise.
    /// </summary>
    public static bool Fits(string? wanted, string? offered)
    {
        static IReadOnlySet<string>? TypesOf(string? schema)
        {
            try
            {
                return string.IsNullOrWhiteSpace(schema) ? null : JsonNode.Parse(schema)?["type"] switch
                {
                    JsonValue single when single.TryGetValue<string>(out var name) => new HashSet<string> { name },
                    JsonArray many => many.Select(entry => entry?.ToString()).OfType<string>().ToHashSet(),
                    _ => null
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (TypesOf(wanted) is not { } asked || TypesOf(offered) is not { } given)
            return true;

        return given.Any(type => asked.Contains(type) || type == "integer" && asked.Contains("number"));
    }

    /// <summary>The items of a JSON array value, each as JSON. A list's items are read this way, one row for each.</summary>
    public static IReadOnlyList<string> Items(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonNode.Parse(json) is JsonArray items ? [.. items.Select(item => item?.ToJsonString() ?? "null")] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The entries of a JSON object value, each key with its value as JSON. A map's entries are read this way, one row
    /// for each.
    /// </summary>
    public static IReadOnlyList<(string Key, string Json)> Entries(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonNode.Parse(json) is JsonObject entries
                ? [.. entries.Select(entry => (entry.Key, entry.Value?.ToJsonString() ?? "null"))]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
