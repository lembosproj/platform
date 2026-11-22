using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>
/// Where the value at one place comes from, shown under the value. It is a word, such as <c>inherited</c>, <c>ref</c>
/// or <c>template</c>, and a detail, as in <c>inherited: Common</c>. A value set where it is read shows nothing more.
/// </summary>
public sealed record ValueSource(string Word, string? Detail = null)
{
    /// <summary>The value as written, where it is a literal. It tells which members the value holds.</summary>
    private JsonNode? Literal { get; init; }

    /// <summary>
    /// For an inherited value, how it is written on the layer it comes from. A place whose value is not known yet is
    /// shown with this source.
    /// </summary>
    public ValueSource? Origin { get; private init; }

    public const string SetHere = "set here";
    public const string Inherited = "inherited";
    public const string Ref = "ref";
    public const string Template = "template";
    public const string Derived = "derived";
    public const string Secret = "secret";
    public const string Default = "default";
    public const string Blueprint = "blueprint";

    /// <summary>
    /// The source of each value that a layer reads, by its name. A member set on its own has a dotted name. A value
    /// that the layer sets has its source from how it was written. A value that the layer reads from the layers above
    /// is inherited from them.
    /// </summary>
    public static IReadOnlyDictionary<string, ValueSource> Of(
        IReadOnlyList<IInputValueFields> here, IReadOnlyList<IInputValueFields> above, string? aboveLabel,
        IReadOnlyDictionary<Guid, string>? targetNames = null) =>
        Of(here, above, _ => aboveLabel, targetNames);

    /// <summary>
    /// The same, but it names, for each value above, the layer that the value comes from.
    /// <paramref name="targetNames"/> names, by its id, what a reference reads. A value stores only the id, and the
    /// <c>endpoint</c> of two bindings differs by nothing else.
    /// </summary>
    public static IReadOnlyDictionary<string, ValueSource> Of(
        IReadOnlyList<IInputValueFields> here, IReadOnlyList<IInputValueFields> above, Func<string, string?> aboveLabel,
        IReadOnlyDictionary<Guid, string>? targetNames = null)
    {
        var sources = new Dictionary<string, ValueSource>(StringComparer.Ordinal);

        foreach (var value in above)
            sources[value.Name] = new ValueSource(Inherited, aboveLabel(value.Name))
            {
                Literal = Parse(value.LiteralJson()),
                Origin = Written(value, targetNames)
            };

        foreach (var value in here)
            sources[value.Name] = Written(value, targetNames) with { Literal = Parse(value.LiteralJson()) };

        return sources;
    }

    private static ValueSource Written(IInputValueFields value, IReadOnlyDictionary<Guid, string>? targetNames) => value.Expression switch
    {
        IReferenceExpressionFields { Reference: IDependencyReferenceFields dependency }
            when targetNames?.GetValueOrDefault(dependency.EntryId) is { } target =>
            new ValueSource(Ref, $"{target} · {dependency.Output}"),
        IReferenceExpressionFields { Reference: IDependencyReferenceFields dependency } =>
            new ValueSource(Ref, $"{dependency.EntryType.ToLowerInvariant()} output {dependency.Output}"),
        IReferenceExpressionFields { Reference: var reference } => new ValueSource(Ref, reference.Written),
        ITemplateExpressionFields template => new ValueSource(Template, template.Text),
        IDerivationExpressionFields derivation => new ValueSource(Derived, derivation.Name),
        // Written "secret:path#key"; the word already says it is a secret.
        ISecretExpressionFields => new ValueSource(Secret, value.Expression.Written["secret:".Length..]),
        _ => new ValueSource(SetHere)
    };

    /// <summary>What the blueprint answers at a place, as a source: its shape, and the expression on hover.</summary>
    public static ValueSource Answered(ContractAnswer answer) => answer.Shape switch
    {
        ContractTree.Reference => new ValueSource(Ref, answer.Text),
        ContractTree.Template => new ValueSource(Template, answer.Text),
        // Written "derived:slotDimensions"; the word already says it is a derivation.
        ContractTree.Derived => new ValueSource(Derived, answer.Text.StartsWith("derived:", StringComparison.Ordinal) ? answer.Text["derived:".Length..] : answer.Text),
        ContractTree.Secret => new ValueSource(Secret, answer.Text.StartsWith("secret:", StringComparison.Ordinal) ? answer.Text["secret:".Length..] : answer.Text),
        _ => new ValueSource(Blueprint)
    };

    /// <summary>
    /// What the blueprint leaves at a place that nothing sets: its answer, else the type's default. Null where it
    /// leaves nothing.
    /// </summary>
    public static (string? Json, ValueSource Source)? Standing(ContractRow row) =>
        row.Answer is { } answer
            ? (answer.Shape == ContractTree.Literal ? answer.Text : null, Answered(answer))
            : row.Default is { } fallback
                ? (fallback, new ValueSource(Default))
                : null;

    /// <summary>
    /// The source shown under a place. It is the source of the place's own name, else the source of the nearest value
    /// that the place is a member of. So a whole <c>image</c> set here is where <c>image.pullPolicy</c> comes from.
    /// </summary>
    public static ValueSource? At(IReadOnlyDictionary<string, ValueSource> sources, string inputName, string path)
    {
        // A table path names an item `[2].name`; a value names it `ports[2].name`, the index on the name it is of.
        var full = path.Length == 0 ? inputName : $"{inputName}.{path}".Replace(".[", "[", StringComparison.Ordinal);
        var segments = ValueName.Parse(full);

        // Walked up a step at a time by the grammar, not cut at the last dot, which can sit inside a quoted key.
        for (var count = segments.Count; count > 0; count--)
        {
            // A whole value is where a member comes from only if it holds that member: a literal object is laid over
            // the default member by member, so what it leaves out still comes from the blueprint.
            if (sources.TryGetValue(ValueName.Join(segments.Take(count)), out var source))
                return count == segments.Count || Holds(source.Literal, segments.Skip(count)) ? source : null;
        }

        return null;
    }

    /// <summary>
    /// Where the values set below a place come from, for a place that has no value of its own, such as a map whose
    /// entries are written one field at a time. It is <c>set here</c> where this layer writes any of them. Otherwise
    /// it is inherited, with the layer they come from when they all come from one layer. Null where nothing below the
    /// place is set.
    /// </summary>
    public static ValueSource? Below(IReadOnlyDictionary<string, ValueSource> sources, string inputName, string path)
    {
        var full = path.Length == 0 ? inputName : $"{inputName}.{path}".Replace(".[", "[", StringComparison.Ordinal);

        var below = sources
            .Where(pair => pair.Key.StartsWith(full + ".", StringComparison.Ordinal) || pair.Key.StartsWith(full + "[", StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .ToList();

        if (below.Count == 0)
            return null;

        if (below.Any(source => source.Word != Inherited))
            return new ValueSource(SetHere);

        var layers = below.Select(source => source.Detail).Distinct().ToList();
        return new ValueSource(Inherited, layers.Count == 1 ? layers[0] : null);
    }

    /// <summary>
    /// Whether a literal has something at a path below it. Anything that is not a literal is taken whole.
    /// </summary>
    private static bool Holds(JsonNode? literal, IEnumerable<ValueNameSegment> path)
    {
        if (literal is null)
            return true;

        var node = literal;

        foreach (var segment in path)
        {
            node = segment.Index is { } index
                ? node is JsonArray items && index < items.Count ? items[index] : null
                : node is JsonObject fields ? fields[segment.Member!] : null;

            if (node is null)
                return false;
        }

        return true;
    }

    private static JsonNode? Parse(string? json)
    {
        if (json is not { Length: > 0 })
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
}
