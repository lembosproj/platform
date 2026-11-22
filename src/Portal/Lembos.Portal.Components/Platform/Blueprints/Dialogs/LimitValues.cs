using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// A limit's value as the sheet's field holds it and as a save sends it (ADR014). A count or a number is itself. A
/// pattern is its text. The allowed values are a list written <c>small, medium</c>. No repeats is a switch.
/// </summary>
public static class LimitValues
{
    public const string MinLength = "MinLength";
    public const string MaxLength = "MaxLength";
    public const string Pattern = "Pattern";
    public const string Minimum = "Minimum";
    public const string Maximum = "Maximum";
    public const string MultipleOf = "MultipleOf";
    public const string MinItems = "MinItems";
    public const string MaxItems = "MaxItems";
    public const string UniqueItems = "UniqueItems";
    public const string MinProperties = "MinProperties";
    public const string MaxProperties = "MaxProperties";
    public const string Enum = "Enum";

    /// <summary>The keywords whose value is a number, typed as one.</summary>
    private static readonly string[] Numbers =
        [MinLength, MaxLength, Minimum, Maximum, MultipleOf, MinItems, MaxItems, MinProperties, MaxProperties, "ExclusiveMinimum", "ExclusiveMaximum"];

    /// <summary>
    /// The keywords that a place of a kind offers, as its fields do (the kinds of <see cref="SchemaTypeDraft"/>).
    /// </summary>
    public static IReadOnlyList<string> KeywordsFor(string kind) => kind switch
    {
        SchemaTypeDraft.Text => [MinLength, MaxLength, Pattern, Enum],
        SchemaTypeDraft.Integer or SchemaTypeDraft.Number => [Minimum, Maximum, MultipleOf, Enum],
        SchemaTypeDraft.List => [MinItems, MaxItems, UniqueItems],
        SchemaTypeDraft.Map => [MinProperties, MaxProperties],
        SchemaTypeDraft.OneOf or SchemaTypeDraft.Any => [Enum],
        _ => []
    };

    /// <summary>What a field shows of a stored value.</summary>
    public static string ToText(string keyword, string json)
    {
        var value = JsonNode.Parse(json);

        return keyword switch
        {
            Pattern => value is JsonValue text && text.TryGetValue<string>(out var pattern) ? pattern : json,
            Enum => string.Join(", ", (value as JsonArray ?? []).Select(Shown)),
            _ => value?.ToJsonString() ?? string.Empty
        };
    }

    /// <summary>What a save sends of a field's text, as JSON.</summary>
    public static string ToJson(string keyword, string text) => keyword switch
    {
        Pattern => JsonValue.Create(text.Trim()).ToJsonString(),
        Enum => new JsonArray([.. Split(text)]).ToJsonString(),
        UniqueItems => "true",
        _ => text.Trim()
    };

    /// <summary>
    /// What is wrong with a field's text before it is sent, or null when nothing is. The server reports anything else.
    /// </summary>
    public static string? Problem(string keyword, string text) =>
        Numbers.Contains(keyword) && !string.IsNullOrWhiteSpace(text)
        && !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? $"{Word(keyword)} is a number."
            : null;

    /// <summary>The keyword as JSON Schema writes it: <c>maxLength</c>.</summary>
    public static string Word(string keyword) => keyword == Enum ? "enum" : JsonNamingPolicy.CamelCase.ConvertName(keyword);

    /// <summary>
    /// The values that a closed set allows. Each is JSON where it parses (<c>3</c>, <c>true</c>), and text otherwise.
    /// </summary>
    private static IEnumerable<JsonNode?> Split(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(value =>
        {
            try
            {
                return JsonNode.Parse(value) is JsonValue parsed && !parsed.TryGetValue<string>(out _)
                    ? parsed
                    : JsonValue.Create(value.Trim('"'));
            }
            catch (JsonException)
            {
                return (JsonNode?)JsonValue.Create(value);
            }
        });

    private static string Shown(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var word) ? word : value?.ToJsonString() ?? "null";
}
