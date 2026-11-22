using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Portal.Components.Shared.Schema;

/// <summary>
/// One input's or output's type, as a form edits it: a kind chosen from a select, an object's properties as rows
/// below it, a list's item type, and a closed set's values. The draft is written back as the JSON Schema fragment that
/// the row stores.
/// </summary>
/// <remarks>
/// <b>It keeps what it does not edit.</b> A schema carries keywords that the selects do not offer, such as a
/// <c>minimum</c>, <c>additionalProperties</c> or a <c>description</c>. Saving a row must not drop them, so every
/// keyword that this class does not own is kept as it was read. Some schemas have a shape that the selects cannot
/// express at all, such as a union of types, a <c>oneOf</c> or a <c>$ref</c>. Such a schema is edited as JSON
/// (<see cref="Json"/>) rather than flattened into something it is not. The selects can express one union: a kind or
/// null (<see cref="Nullable"/>).
/// </remarks>
public sealed class SchemaTypeDraft
{
    public const string Any = "any";
    public const string Text = "string";
    public const string Integer = "integer";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Object = "object";
    public const string List = "array";

    /// <summary>
    /// An object whose keys the author chooses, with every value of one type, such as <c>map(string)</c> or a chart's
    /// labels.
    /// </summary>
    public const string Map = "map";

    /// <summary>
    /// A list of a fixed length, with one type per position, such as Terraform's <c>tuple([string, number])</c>.
    /// </summary>
    public const string Tuple = "tuple";

    public const string OneOf = "enum";
    public const string Json = "json";

    /// <summary>
    /// Every kind, in the order that a select offers them, named the way JSON Schema names them. JSON Schema is the
    /// language the row is stored in, and the one that a module's author already reads.
    /// </summary>
    public static IReadOnlyList<(string Type, string Label)> Types { get; } =
    [
        (Text, "string"),
        (Integer, "integer"),
        (Number, "number"),
        (Boolean, "boolean"),
        (OneOf, "enum"),
        (Object, "object"),
        (Map, "map"),
        (List, "array"),
        (Tuple, "tuple"),
        (Any, "any"),
        (Json, "JSON Schema")
    ];

    /// <summary>
    /// The kinds that a level built with a tool offers, in the tool's words. A module's kinds are HCL's: one number
    /// kind, a tuple, and no closed set, because a module expresses a closed set with a validation. A chart's kinds are
    /// JSON Schema's. Neither offers a schema written as JSON, because an author picks a kind and never writes one. A
    /// type that is stored as JSON, such as a union of two kinds, keeps that kind.
    /// </summary>
    public static IReadOnlyList<(string Type, string Label)> KindsFor(string? tool) =>
        Tools.IsModule(tool) ? ModuleKinds : ChartKinds;

    private static readonly IReadOnlyList<(string Type, string Label)> ChartKinds = [.. Types.Where(kind => kind.Type is not (Json or Tuple))];

    private static readonly IReadOnlyList<(string Type, string Label)> ModuleKinds =
    [
        (Text, "string"),
        (Number, "number"),
        (Boolean, "bool"),
        (Object, "object"),
        (Map, "map"),
        (List, "list"),
        (Tuple, "tuple"),
        (Any, "any")
    ];

    /// <summary>The keywords that the selects own. Every other keyword is kept as read.</summary>
    private static readonly string[] Owned = ["type", "enum", "properties", "required", "items", "uniqueItems"];

    private static readonly string[] Unsayable = ["oneOf", "anyOf", "allOf", "if", "not", "$ref", "const"];

    public string Type { get; set; } = Text;

    public List<SchemaPropertyDraft> Properties { get; } = [];

    /// <summary>A list's item type, or a map's value type.</summary>
    public SchemaTypeDraft? Items { get; set; }

    /// <summary>A tuple's type at each position, in order.</summary>
    public List<SchemaTypeDraft> Positions { get; } = [];

    /// <summary>A closed set, written as the author types it: <c>small, medium, large</c>.</summary>
    public string Values { get; set; } = string.Empty;

    /// <summary>The whole fragment, where it is edited as JSON.</summary>
    public string Raw { get; set; } = string.Empty;

    /// <summary>
    /// Whether an object takes keys beyond its properties. It is off unless the schema says otherwise. A blueprint that
    /// names an object's members has said what the object takes, and the value editors offer only those members (see
    /// SchemaObjectEditor). It is saved as <c>additionalProperties</c> either way, so the stored type records what was
    /// decided.
    /// </summary>
    public bool OpenKeys { get; set; }

    /// <summary>Whether a list's items are unique, which makes the list a set like Terraform's <c>set(T)</c>.</summary>
    public bool Unique { get; set; }

    /// <summary>
    /// Whether null is a value too. It is written as a type list with <c>"null"</c>, such as <c>["string", "null"]</c>,
    /// the way a chart's schema writes it and a contract document reads it (ADR014). A closed set also has null among
    /// its values. It does not apply to the any type, which takes null already.
    /// </summary>
    public bool Nullable { get; set; }

    /// <summary>
    /// Whether the kind is written with a <c>type</c> keyword, which <see cref="Nullable"/> adds null to.
    /// </summary>
    public bool CanBeNullable => Type is not (Any or Json);

    private JsonObject _kept = [];

    public static SchemaTypeDraft From(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return new SchemaTypeDraft { Type = Any };

        try
        {
            return JsonNode.Parse(typeSchema) is JsonObject schema
                ? From(schema)
                : new SchemaTypeDraft { Type = Json, Raw = typeSchema };
        }
        catch (JsonException)
        {
            return new SchemaTypeDraft { Type = Json, Raw = typeSchema };
        }
    }

    public static SchemaTypeDraft From(JsonObject schema)
    {
        // Positions on anything but a list are no tuple the selects can say.
        if (Unsayable.Any(schema.ContainsKey) || schema.ContainsKey("prefixItems") && schema["type"] is not JsonArray && schema["type"]?.ToString() != List)
            return new SchemaTypeDraft { Type = Json, Raw = schema.ToJsonString() };

        if (schema["type"] is JsonArray types)
        {
            if (OrNull(types) is not { } kind)
                return new SchemaTypeDraft { Type = Json, Raw = schema.ToJsonString() };

            var single = (JsonObject)schema.DeepClone();
            single["type"] = kind;

            var draft = From(single);
            draft.Nullable = true;
            return draft;
        }

        return Read(schema);
    }

    /// <summary>
    /// The kind of a type list that is one kind or null, such as <c>["string", "null"]</c>. Null for any other list.
    /// </summary>
    private static string? OrNull(JsonArray types)
    {
        var named = types.Select(type => type is JsonValue value && value.TryGetValue<string>(out var word) ? word : null).ToList();
        var kinds = named.Where(type => type != "null").ToList();

        return named.Count == 2 && kinds is [Text or Integer or Number or Boolean or Object or List] ? kinds[0] : null;
    }

    private static SchemaTypeDraft Read(JsonObject schema)
    {
        var draft = new SchemaTypeDraft { _kept = Keep(schema) };

        if (schema["enum"] is JsonArray values)
        {
            draft.Type = OneOf;

            // Kept beside the values where the schema says it, so a closed set of strings stays one of strings.
            if (schema["type"] is { } declared)
                draft._kept["type"] = declared.DeepClone();

            // Null among the values is the nullable switch, not a value typed with the others.
            draft.Nullable = values.Any(value => value is null);
            draft.Values = string.Join(", ", values.OfType<JsonNode>().Select(value =>
                value is JsonValue text && text.TryGetValue<string>(out var word) ? word : value.ToJsonString()));
            return draft;
        }

        var type = schema["type"]?.ToString();

        // A map is said by additionalProperties alone: keys the author names, each value of one type. An object that
        // declares members as well stays an object, and keeps its additionalProperties as read.
        if (type is Object or null && schema["properties"] is not JsonObject { Count: > 0 } && schema["additionalProperties"] is JsonObject valueType)
        {
            draft.Type = Map;
            draft._kept.Remove("additionalProperties");
            draft._kept.Remove("properties");
            draft.Items = From(valueType);
            return draft;
        }

        if (type == Object || (type is null && schema["properties"] is JsonObject))
        {
            draft.Type = Object;

            // A schema for the extra keys' values stays as read; a plain true or false is the switch.
            switch (schema["additionalProperties"])
            {
                case JsonValue open when open.TryGetValue<bool>(out var allowed):
                    draft.OpenKeys = allowed;
                    draft._kept.Remove("additionalProperties");
                    break;
                case JsonObject:
                    draft.OpenKeys = true;
                    break;
            }

            var required = schema["required"] is JsonArray names
                ? names.Select(name => name?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
                : [];

            foreach (var (name, member) in schema["properties"] as JsonObject ?? [])
            {
                draft.Properties.Add(new SchemaPropertyDraft
                {
                    Name = name,
                    Required = required.Contains(name),
                    Type = member is JsonObject property ? From(property) : new SchemaTypeDraft { Type = Any }
                });
            }

            return draft;
        }

        // A tuple takes nothing past its positions. One that does is not what Terraform means by one, and stays JSON.
        if (type == List && schema["prefixItems"] is JsonArray positions)
        {
            if (schema["items"] is not JsonValue closed || !closed.TryGetValue<bool>(out var more) || more)
                return new SchemaTypeDraft { Type = Json, Raw = schema.ToJsonString() };

            draft.Type = Tuple;
            draft.Positions.AddRange(positions.Select(position => position is JsonObject typed ? From(typed) : new SchemaTypeDraft { Type = Any }));

            foreach (var said in new[] { "prefixItems", "minItems", "maxItems" })
                draft._kept.Remove(said);

            return draft;
        }

        if (type == List)
        {
            draft.Type = List;
            draft.Items = schema["items"] is JsonObject items ? From(items) : new SchemaTypeDraft { Type = Any };
            draft.Unique = schema["uniqueItems"] is JsonValue unique && unique.TryGetValue<bool>(out var isSet) && isSet;
            return draft;
        }

        draft.Type = type switch
        {
            Text or Integer or Number or Boolean => type,
            null => Any,
            _ => Json
        };

        if (draft.Type == Json)
            draft.Raw = schema.ToJsonString();

        return draft;
    }

    /// <summary>Switches kind, keeping what the new kind can use.</summary>
    public void Become(string kind)
    {
        if (kind == Json && Type != Json)
            Raw = ToSchema() ?? "{}";

        if (kind is List or Map)
            Items ??= new SchemaTypeDraft();

        if (kind == Tuple && Positions.Count == 0)
            Positions.Add(new SchemaTypeDraft());

        Type = kind;
    }

    /// <summary>The fragment the row stores, or null for any type.</summary>
    public string? ToSchema() => ToNode()?.ToJsonString();

    /// <summary>Why this would not save, or null.</summary>
    public string? Problem()
    {
        if (Type == Json)
        {
            try
            {
                return string.IsNullOrWhiteSpace(Raw) || JsonNode.Parse(Raw) is JsonObject
                    ? null
                    : "A type is a JSON Schema object.";
            }
            catch (JsonException error)
            {
                return $"The type is not JSON — {error.Message}";
            }
        }

        if (Type == OneOf && SplitValues().Count == 0)
            return "Name the values it may take.";

        if (Type == Object)
        {
            if (Properties.Any(property => string.IsNullOrWhiteSpace(property.Name)))
                return "Every property needs a name.";

            if (Properties.GroupBy(property => property.Name.Trim()).FirstOrDefault(group => group.Count() > 1) is { } twice)
                return $"'{twice.Key}' is a property twice.";

            return Properties.Select(property => property.Type.Problem()).FirstOrDefault(problem => problem is not null);
        }

        if (Type == Tuple)
        {
            return Positions.Count == 0
                ? "A tuple has a type at one position at least."
                : Positions.Select(position => position.Problem()).FirstOrDefault(problem => problem is not null);
        }

        return Type == List ? Items?.Problem() : null;
    }

    private JsonObject? ToNode()
    {
        if (Type == Json)
        {
            try
            {
                return string.IsNullOrWhiteSpace(Raw) ? null : JsonNode.Parse(Raw) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        var node = (JsonObject)_kept.DeepClone();

        switch (Type)
        {
            case OneOf:
                // A closed set takes null only where null is one of its values.
                node["enum"] = new JsonArray([.. SplitValues(), .. Nullable ? new JsonNode?[] { null } : []]);
                break;

            case Object:
                node["type"] = Object;
                var properties = new JsonObject();
                foreach (var property in Properties)
                    properties[property.Name.Trim()] = property.Type.ToNode() ?? new JsonObject();
                node["properties"] = properties;

                var required = Properties.Where(property => property.Required)
                    .Select(property => (JsonNode?)JsonValue.Create(property.Name.Trim()))
                    .ToArray();
                if (required.Length > 0)
                    node["required"] = new JsonArray(required);

                if (!OpenKeys)
                    node["additionalProperties"] = false;
                else if (node["additionalProperties"] is not JsonObject)
                    node["additionalProperties"] = true;
                break;

            case List:
                node["type"] = List;
                if (Items?.ToNode() is { } items)
                    node["items"] = items;
                if (Unique)
                    node["uniqueItems"] = true;
                break;

            case Map:
                node["type"] = Object;
                node["additionalProperties"] = Items?.ToNode() ?? new JsonObject();
                break;

            case Tuple:
                // As a module's import writes one: its length is its positions', and nothing more is taken.
                node["type"] = List;
                node["prefixItems"] = new JsonArray([.. Positions.Select(position => (JsonNode?)(position.ToNode() ?? new JsonObject()))]);
                node["items"] = false;
                node["minItems"] = Positions.Count;
                node["maxItems"] = Positions.Count;
                break;

            case Any:
                break;

            default:
                node["type"] = Type;
                break;
        }

        // Null joins the kind as a type list. A closed set's kind is the one it was read with, if it had one.
        if (Nullable && CanBeNullable && node["type"] is JsonValue kind && kind.TryGetValue<string>(out var said))
            node["type"] = new JsonArray(said, "null");

        return node.Count == 0 ? null : node;
    }

    /// <summary>
    /// The values of a closed set. Each is read as JSON where it is JSON, such as <c>3</c> or <c>true</c>, else as
    /// text.
    /// </summary>
    private List<JsonNode?> SplitValues() =>
    [
        .. Values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value =>
            {
                try
                {
                    return JsonNode.Parse(value) is JsonValue parsed && !parsed.TryGetValue<string>(out _)
                        ? parsed
                        : JsonValue.Create(value.Trim('"'));
                }
                catch (JsonException)
                {
                    return (JsonNode?)JsonValue.Create(value);
                }
            })
    ];

    private static JsonObject Keep(JsonObject schema)
    {
        var kept = new JsonObject();

        foreach (var (key, value) in schema)
        {
            if (!Owned.Contains(key))
                kept[key] = value?.DeepClone();
        }

        return kept;
    }
}

/// <summary>One property of an object type, as a row of the form.</summary>
public sealed class SchemaPropertyDraft
{
    public Guid Key { get; } = Guid.CreateVersion7();

    public string Name { get; set; } = string.Empty;

    public bool Required { get; set; }

    public SchemaTypeDraft Type { get; set; } = new();
}
