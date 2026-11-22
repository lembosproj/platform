using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>A JSON Schema keyword a blueprint may narrow a place of an input with (ADR014).</summary>
public enum LimitKeyword
{
    MinLength = 1,
    MaxLength,
    Pattern,
    Minimum,
    Maximum,
    ExclusiveMinimum,
    ExclusiveMaximum,
    MultipleOf,
    MinItems,
    MaxItems,
    UniqueItems,
    MinProperties,
    MaxProperties,

    /// <summary>The values the place may take: some of a closed set, or a closed set of its own.</summary>
    Enum
}

/// <summary>One limit a blueprint puts on a place of an input, beyond what its tool's type accepts (ADR014).</summary>
public sealed record InputLimit
{
    public InputLimit(string path, LimitKeyword keyword, string value)
    {
        Path = path?.Trim() ?? string.Empty;
        Keyword = Enum.IsDefined(keyword) ? keyword : throw new OrchestratorDomainException($"'{keyword}' is not a limit.");

        try
        {
            Value = JsonNode.Parse(value)?.ToJsonString()
                    ?? throw new OrchestratorDomainException($"{Word} at '{Where}' says nothing: give it a value.");
        }
        catch (JsonException)
        {
            throw new OrchestratorDomainException($"{Word} at '{Where}' is not JSON: {value}.");
        }
    }

    /// <summary>
    /// The place in the input: empty for the input itself, <c>cpu</c> for a member, <c>[]</c> for a list's items.
    /// </summary>
    public string Path { get; }

    public LimitKeyword Keyword { get; }

    /// <summary>The keyword's value as JSON: <c>20</c>, <c>"^[a-z]+$"</c>, <c>["small","medium"]</c>.</summary>
    public string Value { get; }

    /// <summary>The keyword as JSON Schema writes it: <c>maxLength</c>.</summary>
    public string Word => InputLimits.WordOf(Keyword);

    private string Where => Path.Length == 0 ? "the input" : Path;

    public override string ToString() => $"{Path}:{Word}={Value}";
}

/// <summary>
/// What a blueprint's limits may say, and the type they produce (ADR014). A limit only narrows what the tool's type
/// accepts, so a value that the type and its limits accept is one the tool accepts.
/// </summary>
/// <remarks>
/// A layer outside the domain checks whether each allowed value fits the type, because the domain has no JSON Schema
/// validator.
/// </remarks>
public static class InputLimits
{
    /// <summary>The keywords that narrow from below, which a limit may only raise.</summary>
    private static readonly LimitKeyword[] Floors =
        [LimitKeyword.MinLength, LimitKeyword.MinItems, LimitKeyword.MinProperties, LimitKeyword.Minimum, LimitKeyword.ExclusiveMinimum];

    /// <summary>The keywords that narrow from above, which a limit may only lower.</summary>
    private static readonly LimitKeyword[] Ceilings =
        [LimitKeyword.MaxLength, LimitKeyword.MaxItems, LimitKeyword.MaxProperties, LimitKeyword.Maximum, LimitKeyword.ExclusiveMaximum];

    public static string WordOf(LimitKeyword keyword) =>
        keyword == LimitKeyword.Enum ? "enum" : JsonNamingPolicy.CamelCase.ConvertName(keyword.ToString());

    /// <summary>The input's type with every limit written in at its place. Without limits, the type as it is.</summary>
    public static string? Apply(string? typeSchema, IReadOnlyList<InputLimit> limits)
    {
        if (limits.Count == 0)
            return typeSchema;

        var type = Parse(typeSchema) ?? [];

        foreach (var limit in limits)
        {
            if (PlaceOf(type, limit.Path) is { } place)
                place[limit.Word] = JsonNode.Parse(limit.Value);
        }

        return type.ToJsonString();
    }

    /// <summary>Why each limit cannot be put on the type, by limit. Empty when all can.</summary>
    public static IReadOnlyList<(InputLimit Limit, string Problem)> Problems(string name, string? typeSchema, IReadOnlyList<InputLimit> limits)
    {
        var type = Parse(typeSchema) ?? [];
        var problems = new List<(InputLimit, string)>();

        foreach (var twice in limits.GroupBy(limit => (limit.Path, limit.Keyword)).Where(group => group.Count() > 1))
            problems.Add((twice.First(), $"'{At(name, twice.Key.Path)}' says {WordOf(twice.Key.Keyword)} twice. Say it once."));

        foreach (var limit in limits)
        {
            if (Problem(name, type, limit) is { } problem)
                problems.Add((limit, problem));
        }

        // Each place's floor and ceiling together, type and limits as they would be written: a range nothing is in.
        var limited = Parse(Apply(typeSchema, limits)) ?? [];

        foreach (var path in limits.Select(limit => limit.Path).Distinct(StringComparer.Ordinal))
        {
            if (PlaceOf(limited, path) is { } place && Empty(place) is { } empty)
                problems.Add((limits.First(limit => limit.Path == path), $"'{At(name, path)}' {empty}, so no value would fit."));
        }

        return problems;
    }

    /// <summary>The limits as given. Throws the first problem when any limit has one.</summary>
    public static IReadOnlyList<InputLimit> Ensure(string name, string? typeSchema, IReadOnlyList<InputLimit> limits) =>
        Problems(name, typeSchema, limits) is [var first, ..] ? throw new OrchestratorDomainException(first.Problem) : limits;

    /// <summary>The limits a new type still accepts, unchanged. An import drops the others in the same way.</summary>
    public static IReadOnlyList<InputLimit> KeptFor(string name, string? typeSchema, IReadOnlyList<InputLimit> limits)
    {
        var kept = limits.Where(limit => Problem(name, Parse(typeSchema) ?? [], limit) is null).ToList();

        // Two kept limits may still meet in a range nothing is in, against the new type: then the place keeps none.
        var refused = Problems(name, typeSchema, kept).Select(problem => problem.Limit.Path).ToHashSet(StringComparer.Ordinal);
        return [.. kept.Where(limit => !refused.Contains(limit.Path))];
    }

    private static string? Problem(string name, JsonObject type, InputLimit limit)
    {
        var at = At(name, limit.Path);

        if (PlaceOf(type, limit.Path) is not { } place)
            return $"'{at}' is not a place the type describes, so nothing there can be limited.";

        var kinds = KindsOf(place);
        var value = JsonNode.Parse(limit.Value);

        if (FitsKind(limit.Keyword, kinds) is { } kind)
        {
            return kinds is null
                ? $"'{at}' says nothing of its type, so {limit.Word} limits nothing there. Only allowed values do."
                : $"'{at}' is {string.Join(" or ", kinds.Order())}, and {limit.Word} limits {kind}.";
        }

        if (ValueProblem(limit, value) is { } shape)
            return $"{limit.Word} at '{at}' {shape}";

        var own = place[limit.Word];

        return limit.Keyword switch
        {
            LimitKeyword.Pattern when own is not null =>
                $"'{at}' is held to the tool's own pattern already, and a second cannot be said beside it.",
            LimitKeyword.Enum when own is JsonArray allowed && Outside(value as JsonArray, allowed) is { } stray =>
                $"'{at}' takes only {string.Join(", ", allowed.Select(Shown))}, and {Shown(stray)} is not one of them.",
            LimitKeyword.MultipleOf when Number(own) is { } step && Number(value) is { } narrower && !Divides(step, narrower) =>
                $"'{at}' takes multiples of {step} already, and {narrower} is not one of them.",
            _ when Floors.Contains(limit.Keyword) && Number(own) is { } floor && Number(value) < floor =>
                $"'{at}' takes {limit.Word} {floor} already. A limit raises it, never lowers it.",
            _ when Ceilings.Contains(limit.Keyword) && Number(own) is { } ceiling && Number(value) > ceiling =>
                $"'{at}' takes {limit.Word} {ceiling} already. A limit lowers it, never raises it.",
            _ => null
        };
    }

    /// <summary>The kind of value the keyword limits, when the place is not of that kind. Null when it fits.</summary>
    private static string? FitsKind(LimitKeyword keyword, IReadOnlySet<string>? kinds)
    {
        var limits = keyword switch
        {
            LimitKeyword.MinLength or LimitKeyword.MaxLength or LimitKeyword.Pattern => "a string",
            LimitKeyword.Minimum or LimitKeyword.Maximum or LimitKeyword.ExclusiveMinimum or LimitKeyword.ExclusiveMaximum
                or LimitKeyword.MultipleOf => "a number",
            LimitKeyword.MinItems or LimitKeyword.MaxItems or LimitKeyword.UniqueItems => "a list",
            LimitKeyword.MinProperties or LimitKeyword.MaxProperties => "an object",
            _ => null
        };

        if (limits is null)
            return null;

        var of = limits switch
        {
            "a string" => new[] { "string" },
            "a number" => ["number", "integer"],
            "a list" => ["array"],
            _ => ["object"]
        };

        return kinds is not null && kinds.Overlaps(of) ? null : limits;
    }

    private static string? ValueProblem(InputLimit limit, JsonNode? value) => limit.Keyword switch
    {
        LimitKeyword.MinLength or LimitKeyword.MaxLength or LimitKeyword.MinItems or LimitKeyword.MaxItems
            or LimitKeyword.MinProperties or LimitKeyword.MaxProperties
            when Number(value) is not { } count || count < 0 || count != Math.Floor(count) =>
            "is a count: a whole number, 0 or more.",
        LimitKeyword.Minimum or LimitKeyword.Maximum or LimitKeyword.ExclusiveMinimum or LimitKeyword.ExclusiveMaximum
            when Number(value) is null =>
            "is a number.",
        LimitKeyword.MultipleOf when Number(value) is not > 0 =>
            "is a number above 0.",
        LimitKeyword.UniqueItems when value is not JsonValue unique || !unique.TryGetValue<bool>(out var isSet) || !isSet =>
            "is true: a list whose items may repeat is no limit.",
        LimitKeyword.Pattern when value is not JsonValue text || !text.TryGetValue<string>(out var pattern) || !Compiles(pattern) =>
            "is a regular expression, written as a string.",
        LimitKeyword.Enum when value is not JsonArray { Count: > 0 } values =>
            "is a list of the values allowed, one at least.",
        LimitKeyword.Enum when value is JsonArray values
                               && values.Select(item => item?.ToJsonString()).Distinct().Count() < values.Count =>
            "names a value twice.",
        _ => null
    };

    /// <summary>What makes a place's range empty (a floor above its ceiling), or null when values fit.</summary>
    private static string? Empty(JsonObject place)
    {
        foreach (var (low, high) in new[]
                 {
                     ("minLength", "maxLength"), ("minItems", "maxItems"), ("minProperties", "maxProperties"), ("minimum", "maximum")
                 })
        {
            if (Number(place[low]) is { } floor && Number(place[high]) is { } ceiling && floor > ceiling)
                return $"takes {low} {floor} and {high} {ceiling}";
        }

        return null;
    }

    /// <summary>
    /// The schema of a place: the type for the input itself, a member under <c>properties</c>, a list's items for
    /// <c>[]</c>. Null where the type does not describe it.
    /// </summary>
    private static JsonObject? PlaceOf(JsonObject type, string path)
    {
        var place = type;

        foreach (var segment in path.Length == 0 ? [] : path.Split('.'))
        {
            place = segment == "[]"
                ? place["items"] as JsonObject
                : (place["properties"] as JsonObject)?[segment] as JsonObject;

            if (place is null)
                return null;
        }

        return place;
    }

    /// <summary>
    /// The kinds a place's type names: its <c>type</c>, or <c>object</c> or <c>array</c> from its shape. Null for none.
    /// </summary>
    private static IReadOnlySet<string>? KindsOf(JsonObject place) =>
        TypeSchemaLocator.TypesOf(place.ToJsonString()) is { } named ? named
        : place["properties"] is JsonObject ? new HashSet<string>(StringComparer.Ordinal) { "object" }
        : place["items"] is JsonObject ? new HashSet<string>(StringComparer.Ordinal) { "array" }
        : null;

    private static JsonNode? Outside(JsonArray? values, JsonArray allowed) =>
        values?.FirstOrDefault(value => !allowed.Any(one => JsonNode.DeepEquals(one, value)));

    private static bool Divides(double step, double narrower) => Math.Abs(narrower / step - Math.Round(narrower / step)) < 1e-9;

    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;

    private static bool Compiles(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string Shown(JsonNode? value) => value is JsonValue text && text.TryGetValue<string>(out var word) ? word : value?.ToJsonString() ?? "null";

    private static string At(string name, string path) => path.Length == 0 ? name : $"{name}.{path}";

    private static JsonObject? Parse(string? json)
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
}
