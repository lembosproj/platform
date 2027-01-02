using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Language;

namespace Lembos.Mcp.Tools;

/// <summary>One query of the published schema, as a tool an agent can call.</summary>
public sealed class ReadTool
{
    /// <summary>How many rows a list answers with when it is not told.</summary>
    public const int DefaultRows = 25;

    /// <summary>The most rows a list answers with, which is also the API's own limit for a page.</summary>
    public const int MaxRows = 50;

    /// <summary>The longest text a tool answers with when it reads one thing, in characters.</summary>
    internal const int LongestText = 50_000;

    /// <summary>The longest text inside a list, or inside something else that was read.</summary>
    internal const int LongestTextInside = 4_000;

    private readonly PublicSchema _schema;
    private readonly FieldDefinitionNode _query;
    private readonly string _type;

    internal ReadTool(PublicSchema schema, FieldDefinitionNode query)
    {
        _schema = schema;
        _query = query;
        _type = query.Type.NamedType().Name.Value;

        Answer = PublicSchema.IsList(query.Type) ? AnswerShape.List
            : _type.EndsWith("Connection", StringComparison.Ordinal) ? AnswerShape.Connection
            : AnswerShape.Item;

        Name = query.Name.Value;
        Title = Wording.Sentence(Name);
        Permissions = PublicSchema.PermissionsOf(query);
        Description = Describe();
        InputSchema = JsonSerializer.SerializeToElement(Inputs.SchemaOf(schema, Arguments, PagedHere));
    }

    /// <summary>The query's own name, so what an agent calls is what the API's reference documents.</summary>
    public string Name { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>The arguments, as a JSON Schema.</summary>
    public JsonElement InputSchema { get; }

    /// <summary>What the person needs to be offered this tool: every one of them.</summary>
    public IReadOnlyList<string> Permissions { get; }

    public bool IsOfferedTo(IReadOnlySet<string> permissions) => Permissions.All(permissions.Contains);

    internal AnswerShape Answer { get; }

    /// <summary>
    /// For a tool that reads one thing by its name, the list that searches such things by a part of it. Null for any
    /// other tool, and where nothing searches them.
    /// </summary>
    internal string? SearchedWith => Name.EndsWith("ByName", StringComparison.Ordinal)
        ? _schema.Queries
            .Where(query => query.Arguments.Any(argument => argument.Name.Value is "search"))
            .FirstOrDefault(query => RowTypeOf(query.Type.NamedType().Name.Value) == _type)?.Name.Value
        : null;

    /// <summary>
    /// Whether the API answers this list whole, so its rows are paged here. An agent then reads every list one way.
    /// </summary>
    internal bool PagedHere => Answer is AnswerShape.List;

    /// <summary>The query's arguments, without the two that page a list backwards.</summary>
    internal IReadOnlyList<InputValueDefinitionNode> Arguments => Answer is AnswerShape.Connection
        ? [.. _query.Arguments.Where(argument => argument.Name.Value is not ("last" or "before"))]
        : _query.Arguments;

    /// <summary>The GraphQL document for these arguments, asking only for what the person may read.</summary>
    internal string Document(IReadOnlyCollection<string> arguments, IReadOnlySet<string> permissions)
    {
        var used = Arguments.Where(argument => arguments.Contains(argument.Name.Value)).ToList();
        var variables = used.Count is 0
            ? ""
            : $"({string.Join(", ", used.Select(argument => $"${argument.Name.Value}: {argument.Type}"))})";
        var passed = used.Count is 0
            ? ""
            : $"({string.Join(", ", used.Select(argument => $"{argument.Name.Value}: ${argument.Name.Value}"))})";

        return $"query Mcp_{Name}{variables} {{ {Name}{passed} {SelectionFor(permissions)} }}";
    }

    private string SelectionFor(IReadOnlySet<string> permissions)
    {
        var selection = new Selection(_schema, permissions);

        return Answer switch
        {
            _ when _schema.IsLeaf(_type) => "",
            AnswerShape.Connection =>
                $"{{ totalCount pageInfo {{ hasNextPage endCursor }} nodes {selection.Row(RowTypeOf(_type)!)} }}",
            AnswerShape.List => selection.Row(_type),
            _ => selection.Item(_type)
        };
    }

    private string? RowTypeOf(string connection) =>
        _schema.FieldsOf(connection).SingleOrDefault(field => field.Name.Value is "nodes")?.Type.NamedType().Name.Value;

    private string Describe()
    {
        var own = PublicSchema.OneLine(_query.Description?.Value) ?? Wording.DescriptionOf(_query, Answer);

        return Answer is AnswerShape.Item
            ? own
            : $"{own} Answers with short rows, {DefaultRows} unless asked and {MaxRows} at most, the total, and the "
              + "cursor of the next page.";
    }
}

internal enum AnswerShape
{
    Item,
    List,
    Connection
}

/// <summary>A tool's arguments, as the JSON Schema an agent reads before it calls.</summary>
internal static class Inputs
{
    public static JsonObject SchemaOf(
        PublicSchema schema, IReadOnlyList<InputValueDefinitionNode> arguments, bool pagedHere)
    {
        var written = ObjectOf(schema, arguments, []);

        if (pagedHere)
        {
            var properties = (JsonObject)written["properties"]!;
            properties["first"] = First();
            properties["after"] = After();
        }

        return written;
    }

    private static JsonObject First() => new()
    {
        ["type"] = "integer",
        ["description"] = $"How many rows to answer with: {ReadTool.DefaultRows} unless asked.",
        ["minimum"] = 1,
        ["maximum"] = ReadTool.MaxRows,
        ["default"] = ReadTool.DefaultRows
    };

    private static JsonObject After() => new()
    {
        ["type"] = "string",
        ["description"] = "The next cursor of the answer before, to read the rows that follow it."
    };

    private static JsonObject ObjectOf(
        PublicSchema schema, IReadOnlyList<InputValueDefinitionNode> fields, IReadOnlyList<string> path)
    {
        var properties = new JsonObject();
        foreach (var field in fields)
        {
            properties[field.Name.Value] = (path.Count, field.Name.Value) switch
            {
                (0, "first") => First(),
                (0, "after") => After(),
                _ => Property(schema, field, path)
            };
        }

        var written = new JsonObject { ["type"] = "object", ["properties"] = properties };

        if (fields.Where(PublicSchema.IsRequired).Select(field => field.Name.Value).ToList() is { Count: > 0 } required)
            written["required"] = new JsonArray([.. required.Select(name => (JsonNode)name)]);

        // Said, so that an agent's client can refuse a misspelled argument before it is sent.
        written["additionalProperties"] = false;
        return written;
    }

    private static JsonObject Property(
        PublicSchema schema, InputValueDefinitionNode field, IReadOnlyList<string> path)
    {
        var (description, accepted) = PublicSchema.SplitAccepted(field.Description?.Value);
        var written = TypeOf(schema, field.Type, accepted, path);

        if (description is not null)
            written["description"] = description;

        switch (field.DefaultValue)
        {
            case IntValueNode number: written["default"] = number.ToInt64(); break;
            case BooleanValueNode boolean: written["default"] = boolean.Value; break;
            case StringValueNode text: written["default"] = text.Value; break;
            case EnumValueNode value: written["default"] = value.Value; break;
        }

        return written;
    }

    private static JsonObject TypeOf(
        PublicSchema schema, ITypeNode type, IReadOnlyList<string>? accepted, IReadOnlyList<string> path)
    {
        switch (type)
        {
            case NonNullTypeNode required:
                return TypeOf(schema, required.Type, accepted, path);
            case ListTypeNode list:
                return new JsonObject { ["type"] = "array", ["items"] = TypeOf(schema, list.Type, accepted, path) };
        }

        var name = type.NamedType().Name.Value;

        // An input that contains itself is described one level down, and as any object below that.
        if (schema.InputOf(name) is { } input)
        {
            return path.Contains(name)
                ? new JsonObject { ["type"] = "object" }
                : ObjectOf(schema, input.Fields, [.. path, name]);
        }

        if ((schema.EnumValuesOf(name) ?? accepted) is { } values)
        {
            return new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray([.. values.Select(value => (JsonNode)value)])
            };
        }

        return name switch
        {
            "Int" or "Long" => new JsonObject { ["type"] = "integer" },
            "Float" or "Decimal" => new JsonObject { ["type"] = "number" },
            "Boolean" => new JsonObject { ["type"] = "boolean" },
            "UUID" => new JsonObject { ["type"] = "string", ["format"] = "uuid" },
            "DateTime" => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
            _ => new JsonObject { ["type"] = "string" }
        };
    }
}
