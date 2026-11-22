using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>What the blueprint answers at one place in an input: which shape the answer has, and its text.</summary>
/// <param name="Shape">One of the <see cref="ContractTree"/> shape names.</param>
public sealed record ContractAnswer(string Shape, string Text);

/// <summary>One row of an input's or output's type, read as a tree.</summary>
/// <param name="Path">
/// The path from the root, with a dot between segments, such as <c>ingress.className</c>. <c>[]</c> marks a list's
/// items.
/// </param>
/// <param name="Name">The last segment, which is what the row shows.</param>
/// <param name="Default">
/// The default as JSON: the module's default for the root, and the schema's <c>default</c> for a member.
/// </param>
/// <param name="Answer">What the blueprint answers here, or null.</param>
/// <param name="Provider">
/// Who provides this place. Where the place is bound, it is its binding's word. Where the bound members below it all
/// share one word, it is that word. It is null where the members differ, where it would repeat the row above, or where
/// nothing binds the place.
/// </param>
/// <param name="IsDefault">Whether a side may change the answer here. Then the answer is only a default.</param>
/// <param name="Owner">
/// For an input's own row, who has to act for the input (<see cref="ContractPresentation.Owner"/>).
/// </param>
/// <param name="Checks">
/// The rules that the module itself checks a value against at plan, as the messages it fails with. No JSON Schema
/// keyword can say these rules. They are carried as <c>x-lembos-validations</c> (ADR018), so that an author reads them
/// before a run refuses the value.
/// </param>
public sealed record ContractRow(
    string Path,
    string Name,
    int Depth,
    string Type,
    bool Required,
    string? Description,
    string? Default,
    bool HasChildren,
    ContractAnswer? Answer,
    string? Provider = null,
    bool IsDefault = false,
    string? Owner = null,
    IReadOnlyList<string>? Checks = null);

/// <summary>
/// An input or an output as a tree. The row itself comes first, then its type's members below it. So <c>ingress</c>
/// shows <c>className</c> and <c>host</c> under it, each with what the blueprint answers there.
/// </summary>
/// <remarks>
/// The tree is read from the row's own JSON Schema fragment and its bindings, and nothing else. A member that the type
/// does not describe but the blueprint answers is still shown, because the answer is what a reader came to see.
/// </remarks>
public static class ContractTree
{
    public const string Reference = "Reference";
    public const string Template = "Template";
    public const string Literal = "Literal";
    public const string Derived = "Derived";
    public const string Secret = "Secret";

    /// <summary>How deep a type is walked. A schema deeper than this is shown as its summary.</summary>
    private const int MaxDepth = 6;

    public static IReadOnlyList<ContractRow> Of(IInputDefinitionFields input)
    {
        var answers = new Dictionary<string, ContractAnswer>(StringComparer.Ordinal);

        foreach (var binding in input.Bindings)
        {
            // Each as written — a derivation as derived:…, a secret as secret:path#key — which the row's word says again.
            ContractAnswer? answer = binding.Expression is { } expression
                ? new ContractAnswer(
                    expression switch
                    {
                        ILiteralExpressionFields => Literal,
                        ITemplateExpressionFields => Template,
                        IDerivationExpressionFields => Derived,
                        IReferenceExpressionFields => Reference,
                        _ => Secret
                    },
                    expression.Written)
                : null;

            if (answer is not null)
                answers[binding.Path] = answer;
        }

        var providers = input.Bindings.ToDictionary(
            binding => binding.Path, binding => ContractPresentation.ProviderLabel(binding.Provider), StringComparer.Ordinal);

        // A place a side may move: bound with a provider, and answered.
        var defaults = input.Bindings
            .Where(binding => binding.Provider is not null && answers.ContainsKey(binding.Path))
            .Select(binding => binding.Path)
            .ToHashSet(StringComparer.Ordinal);

        var rows = Of(input.Name, input.TypeSchema, input.Required, input.Description, input.DeclaredDefault, answers);
        var said = rows.ToDictionary(row => row.Path, row => ProviderAt(row.Path, providers), StringComparer.Ordinal);

        return
        [
            .. rows.Select(row => row with
            {
                // A member repeating the row above it says nothing a reader has not just read.
                Provider = row.Depth > 0 && said[row.Path] == said.GetValueOrDefault(Parent(row.Path)) ? null : said[row.Path],
                IsDefault = defaults.Contains(row.Path),
                Owner = row.Depth == 0 ? ContractPresentation.Owner(providers.Values) : null
            })
        ];
    }

    /// <summary>
    /// The word of a bound place. For a place with bound members below it, the word that they share. Null where they
    /// differ, for a place that goes with a place bound above it, and for a place that nothing binds.
    /// </summary>
    private static string? ProviderAt(string path, IReadOnlyDictionary<string, string> providers) =>
        providers.TryGetValue(path, out var bound)
            ? bound
            : ContractPresentation.Uniform(providers.Where(entry => IsBelow(entry.Key, path)).Select(entry => entry.Value));

    /// <summary>
    /// The path of the row above a member: the member's path without its last segment. For a top-level member it is
    /// the input's own row.
    /// </summary>
    private static string Parent(string path) =>
        path.LastIndexOf('.') is var dot and > 0 ? path[..dot] : string.Empty;

    public static IReadOnlyList<ContractRow> Of(IOutputDefinitionFields output) =>
        Of(output.Name, output.TypeSchema, required: false, output.Description, declaredDefault: null, answers: null);

    /// <summary>
    /// An output, read with <paramref name="reportedType"/> as its type where its version declares no type of its own.
    /// </summary>
    public static IReadOnlyList<ContractRow> Of(IOutputDefinitionFields output, string? reportedType) =>
        Of(output.Name, string.IsNullOrWhiteSpace(output.TypeSchema) ? reportedType : output.TypeSchema, required: false,
            output.Description, declaredDefault: null, answers: null);

    /// <param name="answers">
    /// What the blueprint answers, by path relative to the root. The empty path is the root.
    /// </param>
    public static IReadOnlyList<ContractRow> Of(
        string name,
        string? typeSchema,
        bool required,
        string? description,
        string? declaredDefault,
        IReadOnlyDictionary<string, ContractAnswer>? answers)
    {
        var schema = Parse(typeSchema);
        var defaults = ParseValue(declaredDefault);
        var rows = new List<ContractRow>();
        var members = new List<ContractRow>();

        Walk(schema, string.Empty, 1, answers, defaults, members);

        // An object's default is read member by member, beside each member, rather than as one line of JSON.
        var spread = defaults is JsonObject && members.Count > 0;

        rows.Add(new ContractRow(
            string.Empty, name, 0, SchemaText.TypeOf(typeSchema), required, description,
            spread ? null : declaredDefault,
            HasChildren: members.Count > 0 || (answers?.Keys.Any(path => path.Length > 0) ?? false),
            answers?.GetValueOrDefault(string.Empty),
            Checks: ChecksOf(schema)));

        rows.AddRange(members);

        // An answer at a member the type does not describe: shown where a reader looks for it, under its root.
        foreach (var (path, answer) in answers ?? new Dictionary<string, ContractAnswer>())
        {
            if (path.Length > 0 && rows.All(row => row.Path != path))
                rows.Add(new ContractRow(path, path, 1, "—", false, null, null, false, answer));
        }

        return rows;
    }

    private static IReadOnlyList<string>? ChecksOf(JsonObject? schema) =>
        schema?[SchemaText.ValidationsKeyword] is JsonArray { Count: > 0 } checks
            ? [.. checks.Select(check => check?.ToString()).OfType<string>()]
            : null;

    private static void Walk(
        JsonObject? schema,
        string path,
        int depth,
        IReadOnlyDictionary<string, ContractAnswer>? answers,
        JsonNode? defaults,
        List<ContractRow> rows)
    {
        if (schema is null || depth > MaxDepth)
            return;

        // A list's members are its items', marked so a reader does not take them for the list's own. A list's
        // default is a list, so it says nothing about any one item's members.
        if (schema["items"] is JsonObject items && items["properties"] is JsonObject)
        {
            Walk(items, path.Length == 0 ? "[]" : $"{path}.[]", depth, answers, defaults: null, rows);
            return;
        }

        if (schema["properties"] is not JsonObject properties)
            return;

        var required = schema["required"] is JsonArray names
            ? names.Select(entry => entry?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];

        foreach (var (key, node) in properties)
        {
            var member = node as JsonObject;
            var memberPath = path.Length == 0 ? key : $"{path}.{key}";
            var memberDefault = (defaults as JsonObject)?[key];
            var before = rows.Count;

            rows.Add(null!);
            Walk(member, memberPath, depth + 1, answers, memberDefault, rows);

            rows[before] = new ContractRow(
                memberPath,
                key,
                depth,
                member is null ? "any" : SchemaText.TypeOf(member.ToJsonString()),
                required.Contains(key),
                member?["description"]?.ToString(),
                // The schema's own default, else what the module's default for the whole input says here; an
                // object's is spread over its members below it.
                rows.Count > before + 1 && memberDefault is JsonObject
                    ? null
                    : member?["default"]?.ToJsonString() ?? memberDefault?.ToJsonString(),
                HasChildren: rows.Count > before + 1,
                answers?.GetValueOrDefault(memberPath),
                Checks: ChecksOf(member));
        }
    }

    private static JsonNode? ParseValue(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject? Parse(string? typeSchema)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            return JsonNode.Parse(typeSchema) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The rows a reader sees while some branches are closed. A row is hidden while any row above it on its path is
    /// closed.
    /// </summary>
    public static IEnumerable<ContractRow> Visible(IEnumerable<ContractRow> rows, IReadOnlySet<string> collapsed) =>
        rows.Where(row => row.Depth == 0 || !collapsed.Any(closed => IsBelow(row.Path, closed)));

    private static bool IsBelow(string path, string ancestor) =>
        ancestor.Length == 0 || path.StartsWith($"{ancestor}.", StringComparison.Ordinal);
}
