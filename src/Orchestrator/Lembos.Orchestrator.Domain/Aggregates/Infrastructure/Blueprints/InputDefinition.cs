using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>What an input is, as an author declares it: the fields a row is written from.</summary>
/// <param name="TypeSchema">A JSON Schema fragment for this input alone. Null where the type is unknown.</param>
/// <param name="DeclaredDefault">What the module uses when nothing is sent, as JSON. Informational.</param>
/// <param name="Bindings">Where it comes from: one binding for the whole input, or one per member.</param>
/// <param name="Limits">Keywords that narrow it beyond its type, at the input or at a member of it.</param>
public sealed record InputDeclaration(
    string Name,
    string? TypeSchema = null,
    bool Required = false,
    string? Description = null,
    string? DeclaredDefault = null,
    IReadOnlyList<InputBinding>? Bindings = null,
    IReadOnlyList<InputLimit>? Limits = null);

/// <summary>
/// One input a blueprint version takes: its type, and for the input or each member of it, who may supply it and
/// what the blueprint answers itself (ADR014).
/// </summary>
/// <remarks>
/// A row rather than a property inside a schema document, so every rule is checked when the input is written, not at
/// publish. The constructor checks every rule again when a row is read back from storage. The rules for bindings,
/// limits and the type are ADR014's.
/// </remarks>
public sealed partial record InputDefinition
{
    private const int MaxNameLength = 256;

    public InputDefinition(
        string name,
        string? typeSchema = null,
        bool required = false,
        string? description = null,
        string? declaredDefault = null,
        IReadOnlyList<InputBinding>? bindings = null,
        IReadOnlyList<InputLimit>? limits = null)
    {
        var normalized = NormalizeName(name);
        var bound = bindings ?? [];

        EnsureBindingsHoldTogether(normalized, bound);
        EnsureDeclaresSomething(normalized, bound);

        var type = ReadTypeSchema(normalized, typeSchema);
        EnsureShapesFit(normalized, type, bound);

        Name = normalized;
        TypeSchema = type;
        Required = required;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        DeclaredDefault = ReadJson(normalized, declaredDefault, "default");
        Bindings = [.. bound.OrderBy(binding => binding.Path, StringComparer.Ordinal)];
        Limits = [.. InputLimits.Ensure(normalized, type, limits ?? [])
            .OrderBy(limit => limit.Path, StringComparer.Ordinal).ThenBy(limit => limit.Keyword)];
    }

    /// <summary>The row an author's declaration comes to.</summary>
    public static InputDefinition From(InputDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);

        return new InputDefinition(
            declaration.Name, declaration.TypeSchema, declaration.Required, declaration.Description,
            declaration.DeclaredDefault, declaration.Bindings, declaration.Limits);
    }

    public string Name { get; }

    public string? TypeSchema { get; }

    public bool Required { get; }

    public string? Description { get; }

    public string? DeclaredDefault { get; }

    public IReadOnlyList<InputBinding> Bindings { get; }

    public IReadOnlyList<InputLimit> Limits { get; }

    /// <summary>The type a value is held to: the tool's, with the blueprint's limits written in (ADR014).</summary>
    public string? CheckedTypeSchema => InputLimits.Apply(TypeSchema, Limits);

    /// <summary>
    /// What the blueprint answers, as the resolver reads it: a leaf for the input itself, an object assembled
    /// member by member, or null where it answers nothing.
    /// </summary>
    public DeclaredValue? Value => AnswerOf(Bindings);

    /// <summary>The answers no side may move, such as the image or who this is.</summary>
    public DeclaredValue? ClosedValue => AnswerOf(Bindings.Where(binding => binding.Provider is null));

    /// <summary>The answers a side may move: defaults, with what that side supplies laid over them.</summary>
    public DeclaredValue? DefaultValue =>
        AnswerOf(Bindings.Where(binding => binding.Provider is InputProvider.Spec or InputProvider.Environment));

    /// <summary>The sides that supply some path of it, once each, in <see cref="InputProvider"/> order.</summary>
    public IReadOnlyList<InputProvider> Providers =>
        [.. Bindings.Select(binding => binding.Provider).OfType<InputProvider>().Distinct().Order()];

    /// <summary>Whether <paramref name="side"/> supplies any path of it: what that side's editor asks for.</summary>
    public bool MaySupply(InputProvider side) => Bindings.Any(binding => binding.Provider == side);

    /// <summary>
    /// Whether the place a value names (the input, or a dotted path into it) may hold an object. A secret can go only
    /// there, because it resolves to a reference the module mounts. True where its type says nothing.
    /// </summary>
    public bool TakesObjectAt(string valueName) =>
        TypeSchemaLocator.TypesAt(TypeSchemaLocator.Wrap(Name, TypeSchema), valueName) is not { } types
        || types.Contains("object");

    /// <summary>
    /// Whether <paramref name="side"/> may write a value at <paramref name="memberPath"/>, and if not, why. The path is
    /// relative to the input, and empty for the whole of it.
    /// </summary>
    /// <remarks>
    /// A path inside a bound path belongs to that binding. A literal object written above several bindings is judged by
    /// its members: <c>image</c> written as <c>{"pullPolicy": "Always"}</c> sets only what the spec may. Any other
    /// value written there belongs to the side only where every binding below it does. An <c>ingress</c> written whole
    /// over an <c>ingress.host</c> that the blueprint answers would move an answer nobody may move.
    /// </remarks>
    /// <param name="literalJson">The value written there, where it is a literal.</param>
    public SupplyVerdict SupplyAt(InputProvider side, string memberPath, string? literalJson = null)
    {
        var path = memberPath.Trim();

        if (Bindings.FirstOrDefault(binding => Covers(binding.Path, path)) is { } covering)
        {
            return covering.Provider switch
            {
                null => new SupplyVerdict(SupplyRefusal.Closed, covering),
                var provider when provider == side => SupplyVerdict.Open,
                _ => new SupplyVerdict(SupplyRefusal.OtherSide, covering)
            };
        }

        if (ObjectOf(literalJson) is { Count: > 0 } members)
        {
            return members
                .Select(member => SupplyAt(
                    side, ValuePath.Member(path, member.Key), member.Value?.ToJsonString()))
                .FirstOrDefault(verdict => !verdict.IsOpen) ?? SupplyVerdict.Open;
        }

        var under = Bindings.Where(binding => Covers(path, binding.Path)).ToList();

        return under.Count == 0
            ? new SupplyVerdict(SupplyRefusal.Nobody, null)
            : under.FirstOrDefault(binding => binding.Provider != side) is { } other
                ? new SupplyVerdict(other.Provider is null ? SupplyRefusal.Closed : SupplyRefusal.OtherSide, other)
                : SupplyVerdict.Open;
    }

    private static JsonObject? ObjectOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="outer"/> is <paramref name="inner"/> or one of its ancestors.</summary>
    private static bool Covers(string outer, string inner) =>
        outer.Length == 0
        || string.Equals(outer, inner, StringComparison.Ordinal)
        || inner.StartsWith($"{outer}.", StringComparison.Ordinal)
        // A map's key written in quotes, as one with a dot is (ValueName): annotations["kubernetes.io/role"].
        || inner.StartsWith($"{outer}[\"", StringComparison.Ordinal);

    /// <summary>
    /// The member paths where the blueprint reads something that differs per environment, and the type does not close
    /// the values it may take. A fixed literal there would pin one environment's answer (ADR014).
    /// </summary>
    /// <remarks>
    /// Where the type cannot tell, its values are taken as open, because the other choice would let a wrong literal
    /// through silently.
    /// </remarks>
    public IReadOnlyList<EnvironmentBoundPath> EnvironmentBoundPaths()
    {
        if (Value is not { } value)
            return [];

        var bound = new List<EnvironmentBoundPath>();
        var document = TypeSchemaLocator.Wrap(Name, TypeSchema);

        foreach (var (path, reference) in value.ReferencesByPath())
        {
            if (!reference.VariesByEnvironment)
                continue;

            var full = path.Length == 0 ? Name : $"{Name}.{path}";
            if (TypeSchemaLocator.ClosesItsValues(document, full))
                continue;

            // One entry per path, not per reference: a template with three holes into the environment is one
            // place an author must not write a literal.
            if (bound.All(existing => existing.Path != path))
                bound.Add(new EnvironmentBoundPath(path, reference));
        }

        return bound;
    }

    /// <summary>What the content hash reads of it; the version says where it is listed.</summary>
    public override string ToString() =>
        $"{Name}:{Required}:{TypeSchema ?? "-"}:{DeclaredDefault ?? "-"}:"
        + string.Join(',', Bindings.Select(binding => binding.ToString()))
        + (Limits.Count == 0 ? string.Empty : $":{string.Join(',', Limits)}");

    /// <summary>
    /// By its bindings' content, not the list's identity: a row read back from storage is the one written.
    /// </summary>
    public bool Equals(InputDefinition? other) =>
        other is not null
        && Name == other.Name
        && TypeSchema == other.TypeSchema
        && Required == other.Required
        && Description == other.Description
        && DeclaredDefault == other.DeclaredDefault
        && Bindings.SequenceEqual(other.Bindings)
        && Limits.SequenceEqual(other.Limits);

    public override int GetHashCode() => HashCode.Combine(Name, TypeSchema, Required, DeclaredDefault, Bindings.Count);

    // ── Rules ──

    /// <summary>
    /// The rule this model exists to enforce. No editor can place an input that nobody supplies and the blueprint does
    /// not answer, and the first anyone would hear of it is the module running without it.
    /// </summary>
    private static void EnsureDeclaresSomething(string name, IReadOnlyCollection<InputBinding> bindings)
    {
        if (bindings.Count == 0)
        {
            throw new OrchestratorDomainException(
                $"'{name}' names no provider and answers nothing, so nothing says where it comes from. "
                + "Give it, or its members, a provider, a value, or both.");
        }

        if (bindings.FirstOrDefault(binding => binding is { Provider: null, Expression: null }) is { } empty)
        {
            throw new OrchestratorDomainException(
                $"'{name}.{empty.Path}' names no provider and answers nothing. Leave it unbound for the module's own "
                + "default, or say where it comes from.");
        }
    }

    /// <summary>
    /// Checks that an answer's shape can be the value of the place it answers. A template makes a string, the one
    /// derivation is a map of strings, and a secret is a reference object. A template that answers an object, or a
    /// derivation or a secret that answers a number, would hand the module a value its own type refuses. Where the type
    /// says nothing, anything fits.
    /// </summary>
    private static void EnsureShapesFit(string name, string? typeSchema, IReadOnlyList<InputBinding> bindings)
    {
        var document = TypeSchemaLocator.Wrap(name, typeSchema);

        foreach (var binding in bindings)
        {
            var at = binding.Path.Length == 0 ? name : $"{name}.{binding.Path}";

            if (TypeSchemaLocator.TypesAt(document, at) is not { } types)
                continue;

            if (binding.Expression is TemplateExpression && !types.Contains("string"))
            {
                throw new OrchestratorDomainException(
                    $"'{at}' is {string.Join(" or ", types.Order())}, and a template makes a string. Read it, or fix it.");
            }

            if (binding.Expression is DerivationExpression derivation && !types.Contains("object"))
            {
                throw new OrchestratorDomainException(
                    $"'{at}' is {string.Join(" or ", types.Order())}, and {derivation} is a map.");
            }

            if (binding.Expression is SecretExpression && !types.Contains("object"))
            {
                throw new OrchestratorDomainException(
                    $"'{at}' is {string.Join(" or ", types.Order())}, and a secret is a reference the module mounts — "
                    + "an object. Give it a place that takes one.");
            }
        }
    }

    /// <summary>
    /// One binding for the whole input or one per member, never both. A whole value beside a member of it would leave
    /// the resolver to guess which wins.
    /// </summary>
    private static void EnsureBindingsHoldTogether(string name, IReadOnlyList<InputBinding> bindings)
    {
        if (bindings.Count == 0)
            return;

        if (bindings.Any(binding => binding.Path.Length == 0) && bindings.Count > 1)
        {
            throw new OrchestratorDomainException(
                $"'{name}' is answered whole and member by member at once. Answer it one way.");
        }

        var duplicate = bindings.GroupBy(binding => binding.Path, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
            throw new OrchestratorDomainException($"'{name}.{duplicate.Key}' is answered twice.");

        // `image` and `image.tag` together would be the same ambiguity one level down.
        var paths = bindings.Select(binding => binding.Path).ToList();
        var nested = paths.FirstOrDefault(path =>
            paths.Any(other => other != path && path.StartsWith($"{other}.", StringComparison.Ordinal)));

        if (nested is not null)
            throw new OrchestratorDomainException($"'{name}.{nested}' sits inside a member that is answered whole.");
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
            throw new OrchestratorDomainException("An input needs a name.");

        if (trimmed.Length > MaxNameLength)
            throw new OrchestratorDomainException($"'{trimmed[..32]}…' is longer than {MaxNameLength} characters.");

        // No dot: a dotted name is how a value addresses a member, and an input called `a.b` would be
        // indistinguishable from member `b` of an input called `a`.
        if (!NamePattern().IsMatch(trimmed))
        {
            throw new OrchestratorDomainException(
                $"'{trimmed}' is not an input name. Use letters, digits, '_' and '-', starting with a letter or '_'.");
        }

        return trimmed;
    }

    private static string? ReadTypeSchema(string name, string? typeSchema)
    {
        if (ReadJson(name, typeSchema, "type") is not { } json)
            return null;

        if (JsonNode.Parse(json) is not JsonObject)
            throw new OrchestratorDomainException($"'{name}': a type is a JSON Schema object, such as {{\"type\": \"string\"}}.");

        return json;
    }

    private static string? ReadJson(string name, string? json, string what)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var _ = JsonDocument.Parse(json);
            return json.Trim();
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"'{name}': the {what} is not JSON — {error.Message}");
        }
    }

    private static DeclaredValue? AnswerOf(IEnumerable<InputBinding> bindings)
    {
        var answered = bindings
            .Select(binding => (binding.Path, Answer: binding.Expression is { } expression ? new DeclaredValue.Leaf(expression) : (DeclaredValue?)null))
            .Where(binding => binding.Answer is not null)
            .ToList();

        return answered switch
        {
            [] => null,
            [{ Path.Length: 0 } whole] => whole.Answer,
            _ => Assemble(answered.Select(binding => (binding.Path.Split('.'), binding.Answer!)))
        };
    }

    /// <summary>Builds the object member bindings describe, nesting by their dotted paths.</summary>
    private static DeclaredValue Assemble(IEnumerable<(string[] Segments, DeclaredValue Value)> members)
    {
        var grouped = members
            .GroupBy(member => member.Segments[0], StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Count() == 1 && group.Single().Segments.Length == 1
                    ? group.Single().Value
                    : Assemble(group.Select(member => (member.Segments[1..], member.Value))),
                StringComparer.Ordinal);

        return new DeclaredValue.Composite(grouped);
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex NamePattern();
}

/// <summary>
/// A member path within an input whose value the blueprint reads per environment, with one of the references that
/// makes it so. A refusal names that reference as what is read there instead.
/// </summary>
/// <param name="Path">Relative to the input: empty for the input itself, <c>host</c> for a member.</param>
public sealed record EnvironmentBoundPath(string Path, ValueReference Reference);

/// <summary>Why a side may not write a value at a path of an input.</summary>
public enum SupplyRefusal
{
    /// <summary>The blueprint answers it, and opens it to nobody.</summary>
    Closed,

    /// <summary>Another side — named by the binding — supplies it.</summary>
    OtherSide,

    /// <summary>Nothing binds it: the module's own default answers it.</summary>
    Nobody
}

/// <summary>Whether a side may write a value at a path of an input, and if not, the binding that says so.</summary>
/// <param name="Refusal">Null where it may.</param>
/// <param name="Binding">The binding that answers or provides the path instead; null where nothing binds it.</param>
public sealed record SupplyVerdict(SupplyRefusal? Refusal, InputBinding? Binding)
{
    public static SupplyVerdict Open { get; } = new(null, null);

    public bool IsOpen => Refusal is null;
}
