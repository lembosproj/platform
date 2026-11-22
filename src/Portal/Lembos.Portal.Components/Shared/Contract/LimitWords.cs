using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>
/// The limits that the blueprint sets on a place of an input, written the way a reader scans a type: <c>at most 20</c>,
/// <c>3 to 20 characters</c>, <c>only small, medium</c> (ADR014).
/// </summary>
public static class LimitWords
{
    /// <summary>The limits at one place and the limits on its items, in one line. Null where there are none.</summary>
    public static string? At(IReadOnlyList<IInputLimitFields> limits, string path)
    {
        var items = path.Length == 0 ? "[]" : $"{path}.[]";
        var own = Say(limits.Where(limit => limit.Path == path).ToList());
        var each = Say(limits.Where(limit => limit.Path == items).ToList());

        return (own, each) switch
        {
            (null, null) => null,
            (_, null) => own,
            (null, _) => $"each item {each}",
            _ => $"{own}; each item {each}"
        };
    }

    /// <summary>
    /// The limits at one place, in the form a builder holds them: by keyword, with each value as JSON. Null where there
    /// are none.
    /// </summary>
    public static string? Of(IReadOnlyDictionary<string, string> limits) =>
        limits.Count == 0 ? null : Say(keyword => limits.GetValueOrDefault(keyword));

    private static string? Say(IReadOnlyList<IInputLimitFields> limits) =>
        limits.Count == 0 ? null : Say(keyword => limits.FirstOrDefault(limit => limit.Keyword == keyword)?.Value);

    private static string? Say(Func<string, string?> Of)
    {
        var parts = new List<string?>
        {
            Range(Of("MinLength"), Of("MaxLength"), "characters"),
            Of("Pattern") is { } pattern ? $"matches {Text(pattern)}" : null,
            Range(Of("Minimum"), Of("Maximum"), null),
            Of("ExclusiveMinimum") is { } above ? $"above {above}" : null,
            Of("ExclusiveMaximum") is { } below ? $"below {below}" : null,
            Of("MultipleOf") is { } step ? $"in steps of {step}" : null,
            Range(Of("MinItems"), Of("MaxItems"), "items"),
            Of("UniqueItems") is not null ? "no repeats" : null,
            Range(Of("MinProperties"), Of("MaxProperties"), "entries"),
            Of("Enum") is { } allowed ? $"only {string.Join(", ", (Parse(allowed) as JsonArray ?? []).Select(Shown))}" : null
        };

        return string.Join(", ", parts.OfType<string>());
    }

    private static string? Range(string? low, string? high, string? unit)
    {
        var said = (low, high) switch
        {
            (null, null) => null,
            ({ } least, null) => $"at least {least}",
            (null, { } most) => $"at most {most}",
            ({ } least, { } most) => $"{least} to {most}"
        };

        return said is null || unit is null ? said : $"{said} {unit}";
    }

    private static string Text(string json) => Parse(json) is JsonValue text && text.TryGetValue<string>(out var said) ? said : json;

    private static string Shown(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var word) ? word : value?.ToJsonString() ?? "null";

    private static JsonNode? Parse(string json)
    {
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
