using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// Values written the way Terraform prints them in a plan: <c>name = value</c>, the names of a block aligned, a map as
/// <c>{ "key" = value }</c> and a list over several lines. A diff of two such texts reads as Terraform's own output
/// does.
/// </summary>
public static partial class TerraformText
{
    /// <summary>What Terraform prints in place of a value it marks sensitive.</summary>
    public const string SensitiveValue = "(sensitive value)";

    /// <summary>
    /// Named values as the lines of one block, sorted by name. The names are padded so that the equals signs line up.
    /// Each value is already written: a value from <see cref="Value"/>, or <see cref="SensitiveValue"/>.
    /// </summary>
    public static string Block(IEnumerable<KeyValuePair<string, string>> values)
    {
        var listed = values.OrderBy(value => value.Key, StringComparer.Ordinal).ToList();
        var width = listed.Count == 0 ? 0 : listed.Max(value => Key(value.Key).Length);

        return string.Join('\n', listed.Select(value => $"{Key(value.Key).PadRight(width)} = {value.Value}"));
    }

    /// <summary>
    /// Each member of a JSON object by name, written as a value. Empty for anything that is not an object.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> Members(string? json) =>
        Parse(json) is JsonObject members
            ? members.Select(member => KeyValuePair.Create(member.Key, Value(member.Value)))
            : [];

    /// <summary>One JSON value as Terraform writes it, with nested values indented two spaces for each level.</summary>
    public static string Value(JsonNode? value, int depth = 0) => value switch
    {
        null => "null",
        JsonArray { Count: 0 } => "[]",
        JsonArray items =>
            $"[\n{string.Join('\n', items.Select(item => $"{Indent(depth + 1)}{Value(item, depth + 1)},"))}\n{Indent(depth)}]",
        JsonObject { Count: 0 } => "{}",
        JsonObject members => $"{{\n{Nested(members, depth + 1)}\n{Indent(depth)}}}",
        _ => value.ToJsonString(Readable)
    };

    /// <summary>
    /// A JSON value, written as Terraform text. Text that is not JSON is written as a quoted string, and a missing
    /// value as <c>null</c>.
    /// </summary>
    public static string Value(string? json) =>
        json is null ? "null" : Parse(json) is { } node ? Value(node) : Value(JsonValue.Create(json));

    private static string Nested(JsonObject members, int depth)
    {
        var width = members.Max(member => Key(member.Key).Length);

        return string.Join('\n', members
            .OrderBy(member => member.Key, StringComparer.Ordinal)
            .Select(member => $"{Indent(depth)}{Key(member.Key).PadRight(width)} = {Value(member.Value, depth)}"));
    }

    /// <summary>A name as Terraform writes it: bare where it is an identifier, quoted where it is not.</summary>
    private static string Key(string name) => Identifier().IsMatch(name) ? name : JsonSerializer.Serialize(name, Readable);

    private static string Indent(int depth) => new(' ', depth * 2);

    private static JsonNode? Parse(string? json)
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

    /// <summary>Text as a reader types it: an accent or a quote in a value is shown, not escaped.</summary>
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex Identifier();
}
