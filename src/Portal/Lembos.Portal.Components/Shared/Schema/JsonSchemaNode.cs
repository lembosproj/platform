using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Portal.Components.Shared.Schema;

/// <summary>What a schema node is, in terms of the input it calls for.</summary>
public enum JsonSchemaType
{
    /// <summary>A closed set of permitted values — a select, never a text box.</summary>
    Choice,

    Text,
    Integer,
    Number,
    Boolean,
    Object,
    Array,

    /// <summary>
    /// An object whose keys the author chooses, such as tags, labels or a map. Every value is of the type of
    /// <see cref="JsonSchemaNode.Items"/>, or of any type where that names none. The author enters one entry at a time.
    /// </summary>
    Map,

    /// <summary>
    /// The schema does not say enough to choose anything narrower, so the value is edited as a JSON document.
    /// </summary>
    Unknown
}

/// <summary>
/// A JSON Schema read for the purpose of rendering a form from it.
/// </summary>
/// <remarks>
/// <b>A reading, not a validator.</b> The orchestrator checks a value against the real schema when the version is
/// published, using a full Draft 2020-12 implementation. This type exists only to decide what to put on screen and what
/// to tell the author while they type. If it is incomplete, the cost is a worse field. If the validator were wrong, the
/// cost would be a wrong refusal.
/// <para>
/// It is shared rather than written for each editor, because the same job comes up wherever someone fills in a type
/// that another person wrote: an input's value on an environment version or a spec version, or a default on a
/// blueprint's row (ADR014). There is one reading, one set of editors, and one place to improve them (ADR017).
/// </para>
/// <para>
/// <b>What it deliberately does not model:</b> <c>oneOf</c>, <c>anyOf</c>, <c>allOf</c>, <c>if</c> and <c>not</c>. A
/// value whose shape depends on another value cannot be shown as a static form without inventing rules that the schema
/// did not state. So those schemas fall back to a JSON document. That is honest, and the author keeps full control of
/// what they send.
/// </para>
/// </remarks>
public sealed record JsonSchemaNode
{
    public required JsonSchemaType Type { get; init; }

    public string? Title { get; init; }
    public string? Description { get; init; }

    /// <summary>The permitted values, for <see cref="JsonSchemaType.Choice"/>.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>This object's members, in the order the schema declares them.</summary>
    public IReadOnlyList<KeyValuePair<string, JsonSchemaNode>> Properties { get; init; } = [];

    /// <summary>
    /// Whether an object takes keys beyond its <see cref="Properties"/>. It does only where the schema says so, with
    /// <c>additionalProperties</c> set to true or to a schema. A blueprint that names an object's members has said what
    /// the object takes.
    /// </summary>
    public bool OpenKeys { get; init; }

    /// <summary>
    /// The type of the values of an object's extra keys, where <see cref="OpenKeys"/> is true and the schema says it.
    /// </summary>
    public JsonSchemaNode? ExtraKeys { get; init; }

    /// <summary>Whether an array's items are unique — a set (<c>uniqueItems</c>).</summary>
    public bool Unique { get; init; }

    /// <summary>
    /// The rules that the tool itself checks a value against, as the messages it fails with. They come from
    /// <c>x-lembos-validations</c> (ADR018), which is read from a module's validation blocks.
    /// </summary>
    public IReadOnlyList<string> Checks { get; init; } = [];

    /// <summary>Which members the schema says must be present.</summary>
    public IReadOnlySet<string> Required { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// What each element of an array looks like, or each value of a <see cref="JsonSchemaType.Map"/>. Null where the
    /// values may be anything.
    /// </summary>
    public JsonSchemaNode? Items { get; init; }

    /// <summary>The schema's own default, shown as what happens if the field is left alone.</summary>
    public JsonNode? Default { get; init; }

    /// <summary>The node as written, for the cases that fall back to editing raw JSON.</summary>
    public string? RawJson { get; init; }

    // Constraints kept for the hints they make possible, never to refuse a value here.
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public int? MinLength { get; init; }
    public int? MaxLength { get; init; }
    public string? Pattern { get; init; }
    public string? Format { get; init; }

    public bool IsRequired(string member) => Required.Contains(member);

    /// <summary>
    /// Reads a schema for rendering.
    /// </summary>
    /// <param name="schemaJson">The node to read — a whole document, or one property of one.</param>
    /// <param name="rootJson">
    /// The document <paramref name="schemaJson"/> came out of, when it came out of one. Needed so a
    /// <c>$ref</c> can be followed: <c>{"$ref": "#/$defs/port"}</c> means nothing without the
    /// document that defines <c>$defs</c>.
    /// </param>
    public static JsonSchemaNode Parse(string? schemaJson, string? rootJson = null)
    {
        if (TryParse(schemaJson) is not { } schema)
            return Unreadable(schemaJson);

        using (schema)
        {
            var root = TryParse(rootJson ?? schemaJson);

            try
            {
                return Read(schema.RootElement, root?.RootElement, depth: 0);
            }
            finally
            {
                root?.Dispose();
            }
        }
    }

    private static JsonSchemaNode Unreadable(string? raw) =>
        new() { Type = JsonSchemaType.Unknown, RawJson = raw };

    /// <summary>
    /// How deep a generated form goes before it stops being an improvement. Deeper than this, the nesting costs more
    /// attention than the JSON it replaces, and the raw document is the better answer.
    /// </summary>
    private const int MaxDepth = 3;

    private static JsonSchemaNode Read(JsonElement node, JsonElement? root, int depth)
    {
        if (node.ValueKind != JsonValueKind.Object)
            return Unreadable(node.GetRawText());

        var resolved = Resolve(node, root) ?? node;
        var raw = resolved.GetRawText();

        // A value whose shape depends on another value cannot be a static form without inventing
        // rules the schema did not state.
        if (HasAny(resolved, "oneOf", "anyOf", "allOf", "if", "not"))
            return Unreadable(raw);

        var common = new JsonSchemaNode
        {
            Type = JsonSchemaType.Unknown,
            Title = Text(resolved, "title"),
            Description = Text(resolved, "description"),
            RawJson = raw,
            Default = resolved.TryGetProperty("default", out var fallback)
                ? JsonNode.Parse(fallback.GetRawText())
                : null,
            Minimum = Number(resolved, "minimum"),
            Maximum = Number(resolved, "maximum"),
            MinLength = (int?)Number(resolved, "minLength"),
            MaxLength = (int?)Number(resolved, "maxLength"),
            Pattern = Text(resolved, "pattern"),
            Format = Text(resolved, "format"),
            Checks = resolved.TryGetProperty(SchemaText.ValidationsKeyword, out var checks) && checks.ValueKind == JsonValueKind.Array
                ? [.. checks.EnumerateArray().Where(check => check.ValueKind == JsonValueKind.String).Select(check => check.GetString()!)]
                : []
        };

        // A closed set is the strongest thing a schema says about a value, so it is read before the
        // type: a property that is both a string and enumerated is still a set to pick from.
        if (resolved.TryGetProperty("enum", out var permitted)
            && permitted.ValueKind == JsonValueKind.Array
            && permitted.EnumerateArray().Any())
        {
            return common with
            {
                Type = JsonSchemaType.Choice,
                Choices =
                [
                    .. permitted.EnumerateArray().Select(option => option.ValueKind == JsonValueKind.String
                        ? option.GetString()!
                        : option.GetRawText())
                ]
            };
        }

        return TypeOf(resolved) switch
        {
            "string" => common with { Type = JsonSchemaType.Text },
            "integer" => common with { Type = JsonSchemaType.Integer },
            "number" => common with { Type = JsonSchemaType.Number },
            "boolean" => common with { Type = JsonSchemaType.Boolean },
            "object" when depth < MaxDepth => ReadObject(common, resolved, root, depth),
            "array" when depth < MaxDepth => ReadArray(common, resolved, root, depth),
            _ => common
        };
    }

    /// <summary>
    /// An object with no declared members is a map, such as <c>config</c>, <c>tags</c> or <c>annotations</c>, whose
    /// keys the author chooses. An object that declares members takes those, and other keys only where it says so.
    /// </summary>
    private static JsonSchemaNode ReadObject(
        JsonSchemaNode common,
        JsonElement node,
        JsonElement? root,
        int depth)
    {
        var extra = node.TryGetProperty("additionalProperties", out var additional) ? additional : (JsonElement?)null;
        var extraSchema = extra is { ValueKind: JsonValueKind.Object } values ? Read(values, root, depth + 1) : null;
        var opens = extra is { ValueKind: JsonValueKind.True or JsonValueKind.Object };

        if (!node.TryGetProperty("properties", out var members)
            || members.ValueKind != JsonValueKind.Object
            || !members.EnumerateObject().Any())
        {
            // An object closed to every key holds nothing to enter.
            return extra is { ValueKind: JsonValueKind.False }
                ? common
                : common with { Type = JsonSchemaType.Map, Items = extraSchema };
        }

        var properties = members
            .EnumerateObject()
            .Select(member => new KeyValuePair<string, JsonSchemaNode>(
                member.Name, Read(member.Value, root, depth + 1)))
            .ToList();

        return properties.Count == 0
            ? common
            : common with
            {
                Type = JsonSchemaType.Object,
                Properties = properties,
                Required = ReadRequired(node),
                OpenKeys = opens,
                ExtraKeys = extraSchema
            };
    }

    private static JsonSchemaNode ReadArray(
        JsonSchemaNode common,
        JsonElement node,
        JsonElement? root,
        int depth)
    {
        // A tuple — `items` as a list, one schema per position — is a different shape from a
        // repeated element, and a row-per-element form would misrepresent it.
        if (!node.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
            return common;

        var element = Read(items, root, depth + 1);

        return element.Type == JsonSchemaType.Unknown
            ? common
            : common with
            {
                Type = JsonSchemaType.Array,
                Items = element,
                Unique = node.TryGetProperty("uniqueItems", out var unique) && unique.ValueKind == JsonValueKind.True
            };
    }

    /// <summary>
    /// Follows a <c>$ref</c> into the document it came from. Only local pointers are followed. A reference to another
    /// document would need a fetch that this code should not make, so it falls back to raw JSON.
    /// </summary>
    private static JsonElement? Resolve(JsonElement node, JsonElement? root)
    {
        if (root is not { } document
            || Text(node, "$ref") is not { } reference
            || !reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        var current = document;

        foreach (var segment in reference[2..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = segment
                .Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);

            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out var next))
                return null;

            current = next;
        }

        return current;
    }

    private static HashSet<string> ReadRequired(JsonElement node)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);

        if (node.TryGetProperty("required", out var names) && names.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in names.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String))
                required.Add(name.GetString()!);
        }

        return required;
    }

    /// <summary>
    /// The single declared type, or null. A union says that the value could have several shapes, and no single input
    /// field serves that.
    /// </summary>
    private static string? TypeOf(JsonElement node) =>
        node.TryGetProperty("type", out var declared) && declared.ValueKind == JsonValueKind.String
            ? declared.GetString()
            : null;

    private static bool HasAny(JsonElement node, params string[] keywords) =>
        keywords.Any(keyword => node.TryGetProperty(keyword, out _));

    private static string? Text(JsonElement node, string keyword) =>
        node.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(JsonElement node, string keyword) =>
        node.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
