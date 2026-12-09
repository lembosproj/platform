using System.Text;
using System.Text.Json;
using HotChocolate.Language;

namespace Lembos.Portal.Components.Reference;

/// <summary>A query the Portal itself runs, offered in the API playground to start from.</summary>
/// <param name="Area">What it is about, from the file it is written in, such as <c>Apis</c>.</param>
/// <param name="Document">The query and every fragment it uses, so it runs as it is.</param>
public sealed record ApiExample(string Name, string Area, string Document, string Variables);

/// <summary>The queries the Portal runs, read once from the copies embedded in this assembly.</summary>
/// <remarks>
/// Real queries rather than generated ones: each is what a page of the Portal asks for, and the client's build checks
/// them against the schema, so an example never names a field the API no longer has. Mutations are left out, because
/// the playground runs queries only. So is a query that selects a field shaped for one of the Portal's screens: the
/// published contract leaves those out (ADR009), and an example should be something a client may build on.
/// </remarks>
public static class ApiExamples
{
    private const string Prefix = "Lembos.Portal.Components.Reference.Operations.";

    private static readonly Lazy<IReadOnlyList<ApiExample>> Embedded = new(() => Read(ApiSchema.Current));

    public static IReadOnlyList<ApiExample> All => Embedded.Value;

    public static ApiExample? Find(string? name) =>
        name is null ? null : All.FirstOrDefault(example => example.Name == name);

    private static List<ApiExample> Read(ApiSchema schema)
    {
        var assembly = typeof(ApiExamples).Assembly;
        var files = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(".graphql", StringComparison.Ordinal))
            .Select(name =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                return (Area: name[Prefix.Length..^".graphql".Length], Text: reader.ReadToEnd());
            })
            .ToList();

        // Fragments are shared across files, so every file's are read before any query is put together.
        var parsed = files
            .Select(file => (file.Area, Bytes: Encoding.UTF8.GetBytes(file.Text)))
            .Select(file => (file.Area, Document: Utf8GraphQLParser.Parse(file.Bytes), file.Bytes))
            .Select(file => (file.Area, file.Document, Sources: Sources(file.Bytes, file.Document)))
            .ToList();
        var fragments = parsed
            .SelectMany(file => file.Document.Definitions.OfType<FragmentDefinitionNode>().Select(fragment => (fragment, file.Sources)))
            .ToDictionary(pair => pair.fragment.Name.Value, pair => (Node: pair.fragment, Source: pair.Sources[pair.fragment]));

        return [.. parsed
            .SelectMany(file => file.Document.Definitions.OfType<OperationDefinitionNode>()
                .Where(operation => operation.Operation == OperationType.Query && operation.Name is not null)
                .Where(operation => InContract(operation.SelectionSet, "Query", fragments, schema))
                .Select(operation => Compose(file.Area, file.Sources[operation], operation, fragments, schema)))
            .OrderBy(example => example.Area, StringComparer.Ordinal)
            .ThenBy(example => example.Name, StringComparer.Ordinal)];
    }

    private static ApiExample Compose(
        string area,
        string source,
        OperationDefinitionNode operation,
        Dictionary<string, (FragmentDefinitionNode Node, string Source)> fragments,
        ApiSchema schema)
    {
        // Every fragment the query spreads, and every one those spread, each once, in the order first met.
        var used = new List<string>();
        var pending = new Queue<ISyntaxNode>([operation]);
        while (pending.TryDequeue(out var node))
        {
            foreach (var spread in Spreads(node))
            {
                if (!used.Contains(spread) && fragments.TryGetValue(spread, out var fragment))
                {
                    used.Add(spread);
                    pending.Enqueue(fragment.Node);
                }
            }
        }

        var document = new StringBuilder(source);
        foreach (var name in used)
            document.Append("\n\n").Append(fragments[name].Source);
        document.Append('\n');

        return new ApiExample(operation.Name!.Value, area, document.ToString(), Variables(operation, schema));
    }

    /// <summary>Whether every field the selection asks for is in the published contract.</summary>
    private static bool InContract(
        SelectionSetNode selections,
        string typeName,
        Dictionary<string, (FragmentDefinitionNode Node, string Source)> fragments,
        ApiSchema schema)
    {
        var type = schema.Find(typeName);
        foreach (var selection in selections.Selections)
        {
            var fits = selection switch
            {
                FieldNode { Name.Value: "__typename" } => true,
                FieldNode field => type?.Fields.FirstOrDefault(candidate => candidate.Name == field.Name.Value) is { } known
                                   && (field.SelectionSet is null || InContract(field.SelectionSet, known.TypeName, fragments, schema)),
                FragmentSpreadNode spread => fragments.TryGetValue(spread.Name.Value, out var fragment)
                                             && InContract(fragment.Node.SelectionSet, fragment.Node.TypeCondition.Name.Value, fragments, schema),
                InlineFragmentNode inline => InContract(inline.SelectionSet, inline.TypeCondition?.Name.Value ?? typeName, fragments, schema),
                _ => false
            };

            if (!fits)
                return false;
        }

        return true;
    }

    private static IEnumerable<string> Spreads(ISyntaxNode node) =>
        node.GetNodes().SelectMany(child => child is FragmentSpreadNode spread
            ? [spread.Name.Value, .. Spreads(child)]
            : Spreads(child));

    /// <summary>Each definition in a file as it is written there, its comments and layout kept.</summary>
    /// <remarks>
    /// From one definition's start to the next one's: a location's end runs on to the end of the token after it. And
    /// in bytes, not characters, because the parser reads UTF-8: an em dash in a comment moves everything after it.
    /// The comments between two definitions head the second one's section, so they are cut from the end of the first.
    /// </remarks>
    private static Dictionary<IDefinitionNode, string> Sources(byte[] bytes, DocumentNode document)
    {
        var definitions = document.Definitions;
        var sources = new Dictionary<IDefinitionNode, string>(ReferenceEqualityComparer.Instance);

        for (var index = 0; index < definitions.Count; index++)
        {
            var start = definitions[index].Location!.Start;
            var end = index + 1 < definitions.Count ? definitions[index + 1].Location!.Start : bytes.Length;
            var lines = Encoding.UTF8.GetString(bytes, start, end - start).TrimEnd().Split('\n').ToList();
            while (lines.Count > 1 && (lines[^1].TrimStart().StartsWith('#') || lines[^1].Trim().Length == 0))
                lines.RemoveAt(lines.Count - 1);
            sources[definitions[index]] = string.Join('\n', lines).Trim();
        }

        return sources;
    }

    /// <summary>
    /// A value for each variable the query needs: a placeholder of its type for a required one, a small page for a
    /// list's <c>first</c>, so the first run is cheap. Optional ones are left out, so the API's defaults apply.
    /// </summary>
    private static string Variables(OperationDefinitionNode operation, ApiSchema schema)
    {
        var values = new Dictionary<string, object?>();
        foreach (var variable in operation.VariableDefinitions)
        {
            var name = variable.Variable.Name.Value;
            if (name == "first" && variable.Type is not NonNullTypeNode)
                values[name] = ApiSampleQuery.SamplePageSize;
            else if (variable.Type is NonNullTypeNode && variable.DefaultValue is null)
                values[name] = ApiSampleQuery.Placeholder(variable.Type.ToString(), NamedType(variable.Type), schema);
        }

        return JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string NamedType(ITypeNode type) => type switch
    {
        NonNullTypeNode nonNull => NamedType(nonNull.Type),
        ListTypeNode list => NamedType(list.Type),
        NamedTypeNode named => named.Name.Value,
        _ => type.ToString()
    };
}
