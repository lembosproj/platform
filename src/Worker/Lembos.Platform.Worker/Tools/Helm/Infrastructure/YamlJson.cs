using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// YAML read as JSON, as YAML 1.2's core schema reads it: a chart's default values, and the objects of a release's
/// manifest.
/// </summary>
internal static partial class YamlJson
{
    /// <summary>A node as JSON; null for a null scalar.</summary>
    public static JsonNode? Of(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(entry => new KeyValuePair<string, JsonNode?>(
            ((YamlScalarNode)entry.Key).Value ?? string.Empty, Of(entry.Value)))),
        YamlSequenceNode list => new JsonArray([.. list.Children.Select(Of)]),
        YamlScalarNode scalar => Scalar(scalar),
        _ => null
    };

    /// <summary>
    /// The first document of <paramref name="text"/> as a JSON object; null where it is not YAML or holds no mapping.
    /// </summary>
    public static JsonObject? ObjectOf(string text)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));

            return stream.Documents.FirstOrDefault()?.RootNode is YamlMappingNode root ? (JsonObject)Of(root)! : null;
        }
        catch (YamlException)
        {
            return null;
        }
    }

    /// <summary>
    /// A scalar as YAML 1.2's core schema reads it. A quoted or block scalar is a string. A plain one may be a bool, a
    /// number or null.
    /// </summary>
    public static JsonValue? Scalar(YamlScalarNode scalar)
    {
        var text = scalar.Value ?? string.Empty;

        if (scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
            return JsonValue.Create(text);

        return text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => JsonValue.Create(true),
            "false" or "False" or "FALSE" => JsonValue.Create(false),
            _ when IntegerPattern().IsMatch(text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) =>
                JsonValue.Create(integer),
            _ when FloatPattern().IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) =>
                JsonValue.Create(number),
            _ => JsonValue.Create(text)
        };
    }

    [GeneratedRegex(@"^[-+]?(0|[1-9][0-9]*)$")]
    private static partial Regex IntegerPattern();

    [GeneratedRegex(@"^[-+]?([0-9]+\.[0-9]*|\.[0-9]+)([eE][-+]?[0-9]+)?$")]
    private static partial Regex FloatPattern();
}
