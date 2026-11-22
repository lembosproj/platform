using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>Terraform's type constraints as the JSON Schema each means (ADR018).</summary>
/// <remarks>
/// An object takes no attribute it does not declare (<c>additionalProperties: false</c>), because Terraform drops one
/// silently. What JSON Schema has no word for is carried as annotations the validator ignores.
/// </remarks>
internal static class TerraformTypes
{
    /// <summary>Annotation: elements of an <c>any</c> collection are converted to one type.</summary>
    public const string Uniform = "x-lembos-uniform";

    /// <summary>Annotation: what the variable's <c>validation</c> blocks require, by their error messages.</summary>
    public const string Validations = "x-lembos-validations";

    // ── Reading ──

    /// <summary>A type constraint as JSON Schema; null for <c>any</c> or a constraint this does not know.</summary>
    public static JsonObject? ToSchema(Hcl.Expression constraint) => constraint switch
    {
        Hcl.Name { Text: "string" } => Primitive("string"),
        Hcl.Name { Text: "number" } => Primitive("number"),
        Hcl.Name { Text: "bool" } => Primitive("boolean"),

        // The quoted constraints of Terraform 0.11, which modules still carry.
        Hcl.Literal { Value: JsonValue legacy } when Is(legacy, "string") => Primitive("string"),
        Hcl.Literal { Value: JsonValue legacy } when Is(legacy, "list") => new JsonObject { ["type"] = "array" },
        Hcl.Literal { Value: JsonValue legacy } when Is(legacy, "map") => new JsonObject { ["type"] = "object" },
        Hcl.Call { Function: "list", Arguments: [var item] } => Collection("array", "items", item),
        Hcl.Call { Function: "set", Arguments: [var item] } => Unique(Collection("array", "items", item)),
        Hcl.Call { Function: "map", Arguments: [var value] } => Collection("object", "additionalProperties", value),
        Hcl.Call { Function: "tuple", Arguments: [Hcl.Tuple positions] } => TupleType(positions),
        Hcl.Call { Function: "tuple" } => new JsonObject { ["type"] = "array" },
        Hcl.Call { Function: "object", Arguments: [Hcl.Object members] } => ObjectType(members),
        _ => null
    };

    /// <summary>
    /// A type as Terraform writes it beside a value in JSON (<c>terraform output -json</c>'s <c>type</c>), as JSON
    /// Schema. Null for <c>"dynamic"</c> or a type this does not know.
    /// </summary>
    /// <remarks>A value's type is what the value is, so an object requires every attribute, and no other.</remarks>
    public static JsonObject? FromJsonType(JsonNode? type) => type switch
    {
        JsonValue primitive when Is(primitive, "string") => Primitive("string"),
        JsonValue primitive when Is(primitive, "number") => Primitive("number"),
        JsonValue primitive when Is(primitive, "bool") => Primitive("boolean"),
        JsonArray { Count: 2 } pair when pair[0] is JsonValue kind && Is(kind, "list") => JsonCollection("array", "items", pair[1]),
        JsonArray { Count: 2 } pair when pair[0] is JsonValue kind && Is(kind, "set") =>
            Unique(JsonCollection("array", "items", pair[1])),
        JsonArray { Count: 2 } pair when pair[0] is JsonValue kind && Is(kind, "map") =>
            JsonCollection("object", "additionalProperties", pair[1]),
        JsonArray { Count: 2 } pair when pair[0] is JsonValue kind && Is(kind, "tuple") && pair[1] is JsonArray positions => new JsonObject
        {
            ["type"] = "array",
            ["prefixItems"] = new JsonArray([.. positions.Select(position => (JsonNode)(FromJsonType(position) ?? []))]),
            ["items"] = false,
            ["minItems"] = positions.Count,
            ["maxItems"] = positions.Count
        },
        JsonArray { Count: >= 2 } pair when pair[0] is JsonValue kind && Is(kind, "object") && pair[1] is JsonObject attributes =>
            JsonObjectType(attributes),
        _ => null
    };

    private static JsonObject JsonObjectType(JsonObject attributes)
    {
        var properties = new JsonObject();

        foreach (var (name, attribute) in attributes)
            properties[name] = FromJsonType(attribute) ?? [];

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };

        if (properties.Count > 0)
            schema["required"] = new JsonArray([.. properties.Select(property => (JsonNode)property.Key)]);

        schema["additionalProperties"] = false;
        return schema;
    }

    private static JsonObject JsonCollection(string type, string keyword, JsonNode? element)
    {
        var schema = new JsonObject { ["type"] = type };

        if (FromJsonType(element) is { } member)
            schema[keyword] = member;
        else if (element is JsonValue dynamic && Is(dynamic, "dynamic"))
            schema[Uniform] = true;

        return schema;
    }

    private static JsonObject ObjectType(Hcl.Object members)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var (name, member) in members.Members)
        {
            if (member is Hcl.Call { Function: "optional", Arguments: [var inner, ..] arguments })
            {
                var property = ToSchema(inner) ?? [];

                if (arguments.Count > 1 && Hcl.TryConstant(arguments[1], out var fallback) && fallback is not null)
                    property["default"] = fallback;

                properties[name] = property;
            }
            else
            {
                properties[name] = ToSchema(member) ?? [];
                required.Add(name);
            }
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };

        if (required.Count > 0)
            schema["required"] = required;

        schema["additionalProperties"] = false;
        return schema;
    }

    /// <summary>One type per position, and exactly as many positions.</summary>
    private static JsonObject TupleType(Hcl.Tuple positions) => new()
    {
        ["type"] = "array",
        ["prefixItems"] = new JsonArray([.. positions.Items.Select(position => (JsonNode)(ToSchema(position) ?? []))]),
        ["items"] = false,
        ["minItems"] = positions.Items.Count,
        ["maxItems"] = positions.Items.Count
    };

    private static JsonObject Unique(JsonObject schema)
    {
        schema["uniqueItems"] = true;
        return schema;
    }

    private static JsonObject Collection(string type, string keyword, Hcl.Expression inner)
    {
        var schema = new JsonObject { ["type"] = type };

        if (ToSchema(inner) is { } member)
            schema[keyword] = member;
        else if (inner is Hcl.Name { Text: "any" })
            schema[Uniform] = true;

        return schema;
    }

    private static JsonObject Primitive(string type) => new() { ["type"] = type };

    private static bool Is(JsonValue value, string text) =>
        value.TryGetValue<string>(out var written) && written == text;
}
