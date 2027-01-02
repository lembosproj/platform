using System.Text.RegularExpressions;
using HotChocolate.Language;

namespace Lembos.Mcp.Tools;

/// <summary>The published GraphQL schema, read for what the tools need: types, permissions and accepted values.</summary>
internal sealed partial class PublicSchema
{
    private const string PermissionPolicy = "permission:";

    private readonly Dictionary<string, IReadOnlyList<FieldDefinitionNode>> _fields;
    private readonly Dictionary<string, IReadOnlyList<string>> _implementations;
    private readonly Dictionary<string, IReadOnlyList<string>> _enums;
    private readonly Dictionary<string, InputObjectTypeDefinitionNode> _inputs;
    private readonly HashSet<string> _withOwnTool;

    private PublicSchema(DocumentNode document)
    {
        var composites = document.Definitions.OfType<ComplexTypeDefinitionNodeBase>().ToList();

        _fields = composites.ToDictionary(type => type.Name.Value, type => type.Fields, StringComparer.Ordinal);
        _enums = document.Definitions.OfType<EnumTypeDefinitionNode>().ToDictionary(
            type => type.Name.Value,
            IReadOnlyList<string> (type) => [.. type.Values.Select(value => value.Name.Value)],
            StringComparer.Ordinal);
        _inputs = document.Definitions.OfType<InputObjectTypeDefinitionNode>()
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);

        _implementations = document.Definitions.OfType<InterfaceTypeDefinitionNode>().ToDictionary(
            type => type.Name.Value,
            IReadOnlyList<string> (type) =>
            [
                .. composites.OfType<ObjectTypeDefinitionNode>()
                    .Where(candidate => candidate.Interfaces.Any(each => each.Name.Value == type.Name.Value))
                    .Select(candidate => candidate.Name.Value)
            ],
            StringComparer.Ordinal);

        Queries = _fields["Query"];

        var readById = Queries
            .Where(query => !IsList(query.Type)
                            && query.Arguments.Where(IsRequired).ToList() is [{ Name.Value: "id" }])
            .Select(query => query.Type.NamedType().Name.Value)
            .ToHashSet(StringComparer.Ordinal);

        // An implementation is read by its interface's tool, and an interface all of whose implementations are read by
        // one is itself only a name for them.
        foreach (var name in readById.ToList())
            readById.UnionWith(_implementations.GetValueOrDefault(name, []));
        readById.UnionWith(_implementations
            .Where(each => each.Value.Count > 0 && each.Value.All(readById.Contains))
            .Select(each => each.Key));

        _withOwnTool = readById;
    }

    public IReadOnlyList<FieldDefinitionNode> Queries { get; }

    public static PublicSchema Load()
    {
        using var stream = typeof(PublicSchema).Assembly.GetManifestResourceStream("schema.graphql")
            ?? throw new InvalidOperationException("The published schema is not embedded in this assembly.");
        using var reader = new StreamReader(stream);

        return Parse(reader.ReadToEnd());
    }

    public static PublicSchema Parse(string schema) => new(Utf8GraphQLParser.Parse(schema));

    public IReadOnlyList<FieldDefinitionNode> FieldsOf(string type) => _fields[type];

    /// <summary>Whether a value of this type is written as it is: a scalar or an enum, with no fields of its own.</summary>
    public bool IsLeaf(string type) => !_fields.ContainsKey(type);

    /// <summary>The object types behind an interface; none for an object type.</summary>
    public IReadOnlyList<string> ImplementationsOf(string type) => _implementations.GetValueOrDefault(type, []);

    public bool IsAbstract(string type) => _implementations.ContainsKey(type);

    /// <summary>Whether a tool reads one of these by its id, so that elsewhere its id and name are enough.</summary>
    public bool HasOwnTool(string type) => _withOwnTool.Contains(type);

    public IReadOnlyList<string>? EnumValuesOf(string type) => _enums.GetValueOrDefault(type);

    public InputObjectTypeDefinitionNode? InputOf(string type) => _inputs.GetValueOrDefault(type);

    /// <summary>The permissions a field asks for. All of them are needed.</summary>
    public static IReadOnlyList<string> PermissionsOf(FieldDefinitionNode field) =>
    [
        .. field.Directives
            .Where(directive => directive.Name.Value is "authorize")
            .SelectMany(directive => directive.Arguments)
            .Where(argument => argument.Name.Value is "policy")
            .Select(argument => ((StringValueNode)argument.Value).Value)
            .Select(policy => policy.StartsWith(PermissionPolicy, StringComparison.Ordinal)
                ? policy[PermissionPolicy.Length..]
                // Kept whole, so it matches no permission and the field is never offered by mistake.
                : policy)
    ];

    public static bool IsList(ITypeNode type) => type switch
    {
        NonNullTypeNode required => IsList(required.Type),
        ListTypeNode => true,
        _ => false
    };

    public static bool IsRequired(InputValueDefinitionNode argument) =>
        argument.Type is NonNullTypeNode && argument.DefaultValue is null;

    /// <summary>
    /// The closed set a description ends with, and the description without it. The schema writes the set there because
    /// these arguments are strings (ADR009).
    /// </summary>
    public static (string? Description, IReadOnlyList<string>? Accepted) SplitAccepted(string? description)
    {
        if (description is null || AcceptedValues().Match(description) is not { Success: true } match)
            return (OneLine(description), null);

        return (OneLine(description[..match.Index]), match.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries));
    }

    public static string? OneLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"(?:Each one|One) of: ([\w\s,.-]+)\.\s*$")]
    private static partial Regex AcceptedValues();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
