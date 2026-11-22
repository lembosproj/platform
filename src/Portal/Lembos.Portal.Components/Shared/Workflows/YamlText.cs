using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// Values written as YAML: <c>name: value</c>, a map's members indented under its name and a list's items as
/// <c>- item</c>, every map sorted by name. A diff of two such texts marks only the values that differ.
/// </summary>
/// <remarks>
/// A string is written bare only where YAML cannot read it as anything else. Any other string is written in double
/// quotes, so <c>"16.4"</c> stays text and <c>"true"</c> is not read as a yes.
/// </remarks>
public static partial class YamlText
{
    /// <summary>
    /// Named values as one mapping, sorted by name. Each value is JSON text. A value that is not JSON is written as a
    /// string.
    /// </summary>
    public static string Block(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var text = new StringBuilder();

        foreach (var value in values.OrderBy(value => value.Key, StringComparer.Ordinal))
        {
            if (text.Length > 0)
                text.Append('\n');

            Member(text, value.Key, Parse(value.Value), depth: 0);
        }

        return text.ToString();
    }

    /// <summary>
    /// One JSON object written as a YAML document, with its members sorted by name. Empty for anything that is not an
    /// object.
    /// </summary>
    public static string Document(string json) =>
        Parse(json) is JsonObject members
            ? Block(members.Select(member => KeyValuePair.Create(member.Key, member.Value?.ToJsonString())))
            : string.Empty;

    private static void Member(StringBuilder text, string name, JsonNode? value, int depth)
    {
        text.Append(Indent(depth)).Append(Scalar(name)).Append(':');
        Value(text, value, depth);
    }

    /// <summary>
    /// A value after its name or its dash. A single value goes on the same line. A value that holds more goes under it.
    /// </summary>
    private static void Value(StringBuilder text, JsonNode? value, int depth)
    {
        switch (value)
        {
            case JsonObject { Count: > 0 } members:
                foreach (var member in members.OrderBy(member => member.Key, StringComparer.Ordinal))
                {
                    text.Append('\n');
                    Member(text, member.Key, member.Value, depth + 1);
                }

                break;

            case JsonArray { Count: > 0 } items:
                foreach (var item in items)
                {
                    text.Append('\n').Append(Indent(depth + 1)).Append('-');
                    Item(text, item, depth + 1);
                }

                break;

            default:
                text.Append(' ').Append(Written(value));
                break;
        }
    }

    /// <summary>
    /// A list's item. A map's first member goes on the dash's line and the rest go under it, as YAML is usually
    /// written.
    /// </summary>
    private static void Item(StringBuilder text, JsonNode? item, int depth)
    {
        if (item is not JsonObject { Count: > 0 } members)
        {
            Value(text, item, depth);
            return;
        }

        var first = true;

        foreach (var member in members.OrderBy(member => member.Key, StringComparer.Ordinal))
        {
            if (first)
            {
                text.Append(' ').Append(Scalar(member.Key)).Append(':');
                Value(text, member.Value, depth + 1);
                first = false;
                continue;
            }

            text.Append('\n');
            Member(text, member.Key, member.Value, depth + 1);
        }
    }

    private static string Written(JsonNode? value) => value switch
    {
        null => "null",
        JsonArray => "[]",
        JsonObject => "{}",
        JsonValue scalar when scalar.TryGetValue<string>(out var text) => Scalar(text),
        _ => value.ToJsonString()
    };

    /// <summary>
    /// A string, bare where YAML reads it back as the same string and in double quotes everywhere else.
    /// </summary>
    private static string Scalar(string text) =>
        Plain().IsMatch(text) && !Reserved().IsMatch(text) ? text : JsonSerializer.Serialize(text, Readable);

    private static string Indent(int depth) => new(' ', depth * 2);

    private static JsonNode? Parse(string? json)
    {
        if (json is null)
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    /// <summary>Text as a reader types it: an accent in a value is shown, not escaped.</summary>
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A letter or an underscore first, then only characters that mean nothing to YAML.</summary>
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_./@-]*$")]
    private static partial Regex Plain();

    /// <summary>The words YAML 1.1 and 1.2 read as a yes, a no or nothing.</summary>
    [GeneratedRegex("^(true|false|yes|no|on|off|y|n|null)$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();
}
