using System.Text;
using System.Text.Json;

namespace Lembos.Portal.Components.Reference;

/// <summary>A query to start from for one root field: the document and the variables it declares.</summary>
public sealed record ApiSampleQuery(string Document, string Variables)
{
    /// <summary>What the console shows before anybody has chosen a field.</summary>
    public static readonly ApiSampleQuery Blank = new(
        """
        # Write a query, or choose "Try it" beside one in the reference's Queries.
        {
          __typename
        }
        """,
        "{}");

    /// <summary>How many scalar fields a sample selects from one type, so a wide type stays readable.</summary>
    private const int FieldsPerType = 10;

    /// <summary>The page size a sample asks a list for: small, because the person only wants to see its shape.</summary>
    internal const int SamplePageSize = 5;

    /// <summary>
    /// A query for <paramref name="field"/>: each required argument a variable, a list asked for one small page, and
    /// the return type's own scalar fields selected.
    /// </summary>
    /// <remarks>
    /// Only one level deep, except a connection's nodes: deeper selections cost more and say less about the field
    /// being tried. The person adds what they need, with the reference beside them.
    /// </remarks>
    public static ApiSampleQuery For(ApiField field, ApiSchema schema)
    {
        var required = field.Arguments.Where(argument => argument.Type.EndsWith('!')).ToList();
        var pageSize = field.Arguments.FirstOrDefault(argument => argument.Name == "first" && !argument.Type.EndsWith('!'));

        var document = new StringBuilder();
        document.Append("query ").Append(char.ToUpperInvariant(field.Name[0])).Append(field.Name[1..]);
        if (required.Count > 0)
            document.Append('(').AppendJoin(", ", required.Select(argument => $"${argument.Name}: {argument.Type}")).Append(')');
        document.Append(" {\n  ").Append(field.Name);

        var passed = required.Select(argument => $"{argument.Name}: ${argument.Name}").ToList();
        if (pageSize is not null)
            passed.Add($"first: {SamplePageSize}");
        if (passed.Count > 0)
            document.Append('(').AppendJoin(", ", passed).Append(')');

        AppendSelection(document, schema.Find(field.TypeName), schema, indent: 2, nodes: true);
        document.Append("\n}\n");

        var variables = required.ToDictionary(argument => argument.Name, argument => Placeholder(argument.Type, argument.TypeName, schema));
        return new ApiSampleQuery(
            document.ToString(),
            JsonSerializer.Serialize(variables, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void AppendSelection(StringBuilder document, ApiType? type, ApiSchema schema, int indent, bool nodes)
    {
        if (type is null || type.Kind is ApiTypeKind.Scalar or ApiTypeKind.Enum)
            return;

        var pad = new string(' ', indent + 2);
        var lines = new List<string>();

        if (type.Kind == ApiTypeKind.Union)
            lines.Add("__typename");

        foreach (var member in type.Fields.Where(member => member.Arguments.All(argument => !argument.Type.EndsWith('!'))))
        {
            if (IsLeaf(member, schema))
            {
                if (lines.Count < FieldsPerType)
                    lines.Add(member.Name);
            }
            else if (nodes && member.Name == "nodes" && type.Name.EndsWith("Connection", StringComparison.Ordinal))
            {
                var inner = new StringBuilder();
                AppendSelection(inner, schema.Find(member.TypeName), schema, indent + 2, nodes: false);
                lines.Add(member.Name + inner);
            }
        }

        if (lines.Count == 0)
            lines.Add("__typename");

        document.Append(" {");
        foreach (var line in lines)
            document.Append('\n').Append(pad).Append(line);
        document.Append('\n').Append(' ', indent).Append('}');
    }

    private static bool IsLeaf(ApiField field, ApiSchema schema) =>
        schema.Find(field.TypeName) is not { Kind: not (ApiTypeKind.Scalar or ApiTypeKind.Enum) };

    /// <summary>A value of the argument's type that parses, for the person to replace.</summary>
    /// <param name="type">How the schema writes the type, such as <c>[UUID!]!</c>.</param>
    /// <param name="typeName">The named type inside it.</param>
    internal static object? Placeholder(string type, string typeName, ApiSchema schema)
    {
        if (type.StartsWith('['))
            return Array.Empty<object>();

        var named = schema.Find(typeName);
        return typeName switch
        {
            "UUID" or "ID" => Guid.Empty,
            "Int" or "Long" or "Float" or "Decimal" => 0,
            "Boolean" => false,
            _ when named?.Kind == ApiTypeKind.Enum => named.Values.FirstOrDefault()?.Name,
            _ when named?.Kind == ApiTypeKind.Input => new Dictionary<string, object?>(),
            _ => ""
        };
    }
}
