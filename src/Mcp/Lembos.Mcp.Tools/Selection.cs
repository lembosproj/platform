using System.Text;
using HotChocolate.Language;

namespace Lembos.Mcp.Tools;

/// <summary>Writes what a tool asks the API for, leaving out what the person may not read.</summary>
/// <remarks>
/// One item comes with its own fields whole. Something else that a tool of its own reads comes as its id and its name,
/// so an answer stays small and says where to read on.
/// </remarks>
internal sealed class Selection(PublicSchema schema, IReadOnlySet<string> permissions)
{
    /// <summary>Between a field's name and the type it was asked of, in an alias that <see cref="NameOf"/> undoes.</summary>
    private const string AliasSeparator = "__";

    /// <summary>How deep values nest before the rest is left out. The API refuses a query deeper than 16.</summary>
    private const int MaxDepth = 7;

    private static readonly string[] Names = ["qualifiedName", "name", "title", "tag"];

    // What tells two instances apart, which have no name.
    private static readonly string[] Places = ["environmentName", "slotName", "subjectName"];

    private readonly StringBuilder _text = new();

    /// <summary>One item, with its own fields whole.</summary>
    public string Item(string type) => Write(() => Fields(type, [type]));

    /// <summary>A row of a list: an item's plain fields, or all of it where no tool reads it on its own.</summary>
    public string Row(string type) => Write(() =>
    {
        if (!schema.HasOwnTool(type))
        {
            Fields(type, [type]);
            return;
        }

        if (schema.IsAbstract(type))
            _text.Append(" __typename");

        foreach (var field in Readable(type).Where(field => schema.IsLeaf(TypeOf(field))))
            _text.Append(' ').Append(field.Name.Value);
    });

    /// <summary>A field's own name, from the name an answer carries it under.</summary>
    public static string NameOf(string answered) =>
        answered.IndexOf(AliasSeparator, StringComparison.Ordinal) is > 0 and var end ? answered[..end] : answered;

    private string Write(Action fields)
    {
        _text.Clear();
        _text.Append('{');
        fields();

        return _text.Append(" }").ToString();
    }

    private void Fields(string type, IReadOnlyList<string> path)
    {
        var shared = Readable(type);

        if (schema.IsAbstract(type))
            _text.Append(" __typename");

        foreach (var field in shared)
            Field(field, alias: null, path);

        if (!schema.IsAbstract(type))
            return;

        var sharedNames = shared.Select(field => field.Name.Value).ToHashSet(StringComparer.Ordinal);
        var own = schema.ImplementationsOf(type).ToDictionary(
            implementation => implementation,
            implementation => Readable(implementation).Where(field => !sharedNames.Contains(field.Name.Value)).ToList());

        // GraphQL refuses two fields of one name whose types differ, even where no object has both.
        var ambiguous = own.Values.SelectMany(fields => fields)
            .GroupBy(field => field.Name.Value)
            .Where(same => same.Select(field => field.Type.ToString()).Distinct().Count() > 1)
            .Select(same => same.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var (implementation, fields) in own.Where(each => each.Value.Count > 0))
        {
            var lengthBefore = _text.Length;
            _text.Append(" ... on ").Append(implementation).Append(" {");
            var lengthOpened = _text.Length;

            foreach (var field in fields)
            {
                var name = field.Name.Value;
                Field(field, ambiguous.Contains(name) ? $"{name}{AliasSeparator}{implementation}" : null, path);
            }

            if (_text.Length == lengthOpened)
                _text.Length = lengthBefore;
            else
                _text.Append(" }");
        }
    }

    private void Field(FieldDefinitionNode field, string? alias, IReadOnlyList<string> path)
    {
        var type = TypeOf(field);
        var start = _text.Length;

        _text.Append(' ');
        if (alias is not null)
            _text.Append(alias).Append(": ");
        _text.Append(field.Name.Value);

        if (schema.IsLeaf(type))
            return;

        _text.Append(" {");
        var opened = _text.Length;

        if (schema.HasOwnTool(type))
            Reference(type);
        else if (!path.Contains(type) && path.Count < MaxDepth)
            Fields(type, [.. path, type]);

        // Nothing inside may be read, or the type is already being written further out.
        if (_text.Length == opened)
            _text.Length = start;
        else
            _text.Append(" }");
    }

    private void Reference(string type)
    {
        var fields = Readable(type).Select(field => field.Name.Value).ToHashSet(StringComparer.Ordinal);

        if (schema.IsAbstract(type))
            _text.Append(" __typename");
        if (fields.Contains("id"))
            _text.Append(" id");

        if (Names.FirstOrDefault(fields.Contains) is { } name)
        {
            _text.Append(' ').Append(name);
            return;
        }

        foreach (var place in Places.Where(fields.Contains))
            _text.Append(' ').Append(place);
    }

    /// <summary>The fields the person may read that need no argument.</summary>
    private List<FieldDefinitionNode> Readable(string type) =>
    [
        .. schema.FieldsOf(type).Where(field =>
            field.Arguments.Count is 0 && PublicSchema.PermissionsOf(field).All(permissions.Contains))
    ];

    private static string TypeOf(FieldDefinitionNode field) => field.Type.NamedType().Name.Value;
}
