using HotChocolate.Language;

namespace Lembos.Portal.Components.Reference;

/// <summary>What a type in the schema is, in the order the reference lists them.</summary>
public enum ApiTypeKind
{
    Operations,
    Object,
    Interface,
    Union,
    Input,
    Enum,
    Scalar
}

/// <summary>A type of the API, as the reference shows it.</summary>
/// <param name="Members">A union's member types, or the interfaces an object or interface implements.</param>
/// <param name="Module">
/// The module whose operations reach the type in the fewest steps, or null when several reach it as closely: a type
/// they share.
/// </param>
public sealed record ApiType(
    string Name,
    ApiTypeKind Kind,
    string? Description,
    IReadOnlyList<ApiField> Fields,
    IReadOnlyList<ApiEnumValue> Values,
    IReadOnlyList<string> Members,
    string? Module = null);

/// <summary>A field, an input field or an argument.</summary>
/// <param name="Type">How the schema writes the type, such as <c>[Api!]!</c>.</param>
/// <param name="TypeName">The named type inside it, which the reference links to.</param>
/// <param name="Permission">The permission a root field asks for, read from its <c>@authorize</c> directive.</param>
/// <param name="Module">The module a root field belongs to, read from its <c>@tag</c> directive.</param>
public sealed record ApiField(
    string Name,
    string? Description,
    string Type,
    string TypeName,
    IReadOnlyList<ApiField> Arguments,
    string? Permission,
    string? Deprecation,
    string? Module = null);

public sealed record ApiEnumValue(string Name, string? Description, string? Deprecation);

/// <summary>
/// The platform's published API contract, read once from the copy embedded in this assembly.
/// </summary>
/// <remarks>
/// The contract and not a live introspection: it is what a client may build on, it carries the same descriptions,
/// and it needs neither a token nor a round trip to read. It ships in the same release as the Orchestrator that serves
/// it, so the two describe the same API.
/// </remarks>
public sealed class ApiSchema
{
    private const string Resource = "Lembos.Portal.Components.Reference.orchestrator.schema.graphql";

    private static readonly Lazy<string> Text = new(ReadEmbedded);

    private static readonly Lazy<ApiSchema> Embedded = new(() => Parse(Text.Value));

    private static readonly Lazy<string> TextVersion = new(() =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Text.Value)))[..12]);

    /// <summary>Where the Portal serves <see cref="ContractText"/>.</summary>
    public const string ContractPath = "/reference/api/schema.graphql";

    /// <summary>The contract's address with its digest, so a browser keeps it until a release changes it.</summary>
    public static string ContractUrl => $"{ContractPath}?v={ContractVersion}";

    /// <summary>The contract as written, for the console's editor to complete and check queries against.</summary>
    public static string ContractText => Text.Value;

    /// <summary>A digest of <see cref="ContractText"/>, so its address changes when it does and a browser may keep it.</summary>
    public static string ContractVersion => TextVersion.Value;

    /// <summary>The query and mutation roots, under the names the reference gives them.</summary>
    public static readonly IReadOnlyDictionary<string, string> RootTitles = new Dictionary<string, string>
    {
        ["Query"] = "Queries",
        ["Mutation"] = "Mutations"
    };

    /// <summary>The modules a root field is tagged with, in the order the platform's documentation lists them.</summary>
    public static readonly IReadOnlyList<(string Tag, string Title)> Modules =
    [
        ("catalog", "Catalog"),
        ("infrastructure", "Infrastructure"),
        ("delivery", "Delivery"),
        ("governance", "Governance"),
        ("organization", "Organization"),
        ("automation", "Automation")
    ];

    /// <summary>The group of what no module reaches before the others: page info, scalars, the errors of a payload.</summary>
    public const string SharedTitle = "Shared";

    public static string ModuleTitle(string? tag) =>
        Modules.FirstOrDefault(module => module.Tag == tag).Title ?? SharedTitle;

    public static ApiSchema Current => Embedded.Value;

    public IReadOnlyList<ApiType> Types { get; }

    private readonly Dictionary<string, ApiType> _byName;

    private ApiSchema(IReadOnlyList<ApiType> types)
    {
        Types = types;
        _byName = types.ToDictionary(type => type.Name, StringComparer.Ordinal);
    }

    public ApiType? Find(string? name) =>
        name is not null && _byName.TryGetValue(name, out var type) ? type : null;

    /// <summary>
    /// The types whose name, or any of whose fields' or values' names or descriptions, contain <paramref name="text"/>.
    /// </summary>
    public IReadOnlyList<ApiType> Search(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Types;

        var term = text.Trim();
        return [.. Types.Where(type => Matches(type.Name, term) || Matches(type.Description, term)
            || type.Fields.Any(field => Matches(field.Name, term) || Matches(field.Description, term))
            || type.Values.Any(value => Matches(value.Name, term) || Matches(value.Description, term)))];
    }

    private static bool Matches(string? text, string term) =>
        text is not null && text.Contains(term, StringComparison.OrdinalIgnoreCase);

    internal static ApiSchema Parse(string sdl)
    {
        var document = Utf8GraphQLParser.Parse(sdl);
        var types = new List<ApiType>();

        foreach (var definition in document.Definitions)
        {
            var type = definition switch
            {
                ObjectTypeDefinitionNode node => new ApiType(
                    node.Name.Value,
                    RootTitles.ContainsKey(node.Name.Value) ? ApiTypeKind.Operations : ApiTypeKind.Object,
                    node.Description?.Value,
                    [.. node.Fields.Select(Field).OrderBy(field => field.Name, StringComparer.Ordinal)],
                    [],
                    [.. node.Interfaces.Select(member => member.Name.Value)]),
                InterfaceTypeDefinitionNode node => new ApiType(
                    node.Name.Value, ApiTypeKind.Interface, node.Description?.Value,
                    [.. node.Fields.Select(Field).OrderBy(field => field.Name, StringComparer.Ordinal)],
                    [], [.. node.Interfaces.Select(member => member.Name.Value)]),
                UnionTypeDefinitionNode node => new ApiType(
                    node.Name.Value, ApiTypeKind.Union, node.Description?.Value, [], [],
                    [.. node.Types.Select(member => member.Name.Value)]),
                InputObjectTypeDefinitionNode node => new ApiType(
                    node.Name.Value, ApiTypeKind.Input, node.Description?.Value,
                    [.. node.Fields.Select(Input).OrderBy(field => field.Name, StringComparer.Ordinal)], [], []),
                EnumTypeDefinitionNode node => new ApiType(
                    node.Name.Value, ApiTypeKind.Enum, node.Description?.Value, [],
                    [.. node.Values.Select(value => new ApiEnumValue(
                        value.Name.Value, value.Description?.Value, Deprecation(value.Directives)))], []),
                ScalarTypeDefinitionNode node => new ApiType(
                    node.Name.Value, ApiTypeKind.Scalar, node.Description?.Value, [], [], []),
                _ => null
            };

            if (type is not null)
                types.Add(type);
        }

        // Queries before mutations, as a client reads before it writes; every other type by name within its kind.
        string[] roots = ["Query", "Mutation"];
        return new ApiSchema([.. WithModules(types)
            .OrderBy(type => type.Kind)
            .ThenBy(type => Array.IndexOf(roots, type.Name) is var root and >= 0 ? root : roots.Length)
            .ThenBy(type => type.Name, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Each type with the module nearest to it: a breadth-first walk from each module's root fields, through fields,
    /// arguments, union members and implementations. The tags are on root fields only, so this is how a type is placed.
    /// </summary>
    /// <remarks>
    /// Nearest rather than any: everything links to everything a few steps out (an API names its owner group), so a
    /// type placed in every module that reaches it at all would be shared by nearly all of them.
    /// </remarks>
    private static IEnumerable<ApiType> WithModules(List<ApiType> types)
    {
        var byName = types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var implementations = types
            .Where(type => type.Kind is ApiTypeKind.Object or ApiTypeKind.Interface)
            .SelectMany(type => type.Members.Select(member => (Interface: member, type.Name)))
            .ToLookup(pair => pair.Interface, pair => pair.Name, StringComparer.Ordinal);
        var rootFields = types.Where(type => type.Kind == ApiTypeKind.Operations).SelectMany(type => type.Fields).ToList();

        IEnumerable<string> Next(ApiType type) =>
            type.Fields.SelectMany(field => field.Arguments.Select(argument => argument.TypeName).Prepend(field.TypeName))
                .Concat(type.Kind == ApiTypeKind.Union ? type.Members : [])
                .Concat(implementations[type.Name]);

        var distances = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (tag, _) in Modules)
        {
            var reached = new Dictionary<string, int>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (var start in rootFields.Where(field => field.Module == tag)
                         .SelectMany(field => field.Arguments.Select(argument => argument.TypeName).Prepend(field.TypeName)))
            {
                if (byName.ContainsKey(start) && reached.TryAdd(start, 0))
                    queue.Enqueue(start);
            }

            while (queue.TryDequeue(out var name))
            {
                foreach (var next in Next(byName[name]))
                {
                    if (byName.TryGetValue(next, out var type) && type.Kind != ApiTypeKind.Operations
                        && reached.TryAdd(next, reached[name] + 1))
                        queue.Enqueue(next);
                }
            }

            distances[tag] = reached;
        }

        foreach (var type in types)
        {
            var nearest = distances
                .Where(module => module.Value.ContainsKey(type.Name))
                .GroupBy(module => module.Value[type.Name])
                .OrderBy(group => group.Key)
                .FirstOrDefault()?
                .Select(module => module.Key)
                .ToList();

            yield return type.Kind != ApiTypeKind.Operations && nearest is [var only] ? type with { Module = only } : type;
        }
    }

    private static ApiField Field(FieldDefinitionNode node) => new(
        node.Name.Value,
        node.Description?.Value,
        node.Type.ToString(),
        NamedType(node.Type),
        [.. node.Arguments.Select(Input)],
        Permission(node.Directives),
        Deprecation(node.Directives),
        StringArgument(node.Directives, "tag", "name"));

    private static ApiField Input(InputValueDefinitionNode node) => new(
        node.Name.Value,
        node.Description?.Value,
        node.Type.ToString(),
        NamedType(node.Type),
        [],
        null,
        Deprecation(node.Directives));

    private static string NamedType(ITypeNode type) => type switch
    {
        NonNullTypeNode nonNull => NamedType(nonNull.Type),
        ListTypeNode list => NamedType(list.Type),
        NamedTypeNode named => named.Name.Value,
        _ => type.ToString()
    };

    /// <summary>
    /// The permission an <c>@authorize(policy: "permission:…")</c> directive names, without its prefix: the name a
    /// role's page shows.
    /// </summary>
    private static string? Permission(IReadOnlyList<DirectiveNode> directives) =>
        StringArgument(directives, "authorize", "policy") is { } policy && policy.StartsWith("permission:", StringComparison.Ordinal)
            ? policy["permission:".Length..]
            : null;

    private static string? Deprecation(IReadOnlyList<DirectiveNode> directives) =>
        directives.Any(directive => directive.Name.Value == "deprecated")
            ? StringArgument(directives, "deprecated", "reason") ?? "Deprecated."
            : null;

    private static string? StringArgument(IReadOnlyList<DirectiveNode> directives, string directive, string argument) =>
        directives
            .Where(node => node.Name.Value == directive)
            .SelectMany(node => node.Arguments)
            .Where(node => node.Name.Value == argument)
            .Select(node => node.Value)
            .OfType<StringValueNode>()
            .Select(value => value.Value)
            .FirstOrDefault();

    private static string ReadEmbedded()
    {
        using var stream = typeof(ApiSchema).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"The API contract is not embedded as {Resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
