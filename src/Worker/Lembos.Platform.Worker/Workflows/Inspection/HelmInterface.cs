using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>A chart's interface: its top-level values as inputs, with defaults from <c>values.yaml</c>.</summary>
/// <remarks>Shared schema definitions are inlined, so an input's type is complete on its own.</remarks>
internal static partial class HelmInterface
{
    private const int MaxRefHops = 8;

    public static SourceInterfaceReading Read(string chartDirectory)
    {
        var valuesPath = new[] { "values.yaml", "values.yml" }
            .Select(name => Path.Combine(chartDirectory, name))
            .FirstOrDefault(File.Exists);

        var schemaPath = Path.Combine(chartDirectory, "values.schema.json");

        if (valuesPath is null && !File.Exists(schemaPath))
            throw new SourceInterfaceException("The chart has neither a values.yaml nor a values.schema.json.");

        var valuesText = valuesPath is null ? string.Empty : File.ReadAllText(valuesPath);
        var values = Values(valuesText);
        var descriptions = Descriptions(valuesText);

        var inputs = File.Exists(schemaPath)
            ? FromSchema(Schema(schemaPath), values, descriptions)
            : [.. values.Select(entry => new DiscoveredInput(
                entry.Key,
                Infer(entry.Value)?.ToJsonString(),
                Required: false,
                descriptions.GetValueOrDefault(entry.Key),
                Json(entry.Value)))];

        return new SourceInterfaceReading(inputs, [], PublishesOutputs: false, Providers: []);
    }

    // ── With a schema ──

    private static List<DiscoveredInput> FromSchema(
        JsonObject root,
        IReadOnlyList<KeyValuePair<string, YamlNode>> values,
        IReadOnlyDictionary<string, string> descriptions)
    {
        var properties = Resolve(root, root, 0)?["properties"] as JsonObject ?? [];
        var required = root["required"] is JsonArray names
            ? names.Select(name => name?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];

        var inputs = new List<DiscoveredInput>();

        foreach (var (name, node) in properties)
        {
            var type = node is JsonObject property ? Inline(property, root, 0) : null;
            var value = values.FirstOrDefault(entry => entry.Key == name).Value;
            // The input's own default and description are the row's, not its type's (ADR014).
            var schemaDefault = type?["default"]?.ToJsonString();
            var description = Text(type?["description"]);
            type?.Remove("default");
            type?.Remove("description");

            inputs.Add(new DiscoveredInput(
                name,
                type?.ToJsonString(),
                required.Contains(name),
                description ?? descriptions.GetValueOrDefault(name),
                schemaDefault ?? (value is null ? null : Json(value))));
        }

        // A value the schema does not mention is still one the chart reads.
        foreach (var (name, value) in values.Where(entry => properties[entry.Key] is null))
        {
            inputs.Add(new DiscoveredInput(
                name, Infer(value)?.ToJsonString(), Required: false, descriptions.GetValueOrDefault(name), Json(value)));
        }

        return inputs;
    }

    private static JsonObject Schema(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                   ?? throw new SourceInterfaceException("values.schema.json is not a JSON object.");
        }
        catch (JsonException error)
        {
            throw new SourceInterfaceException($"values.schema.json is not JSON: {error.Message}", error);
        }
    }

    /// <summary>A property with every local <c>$ref</c> below it replaced by what it points at.</summary>
    /// <remarks>A cycle, such as a tree type that refers to itself, stops at a fixed depth as an object.</remarks>
    private static JsonObject Inline(JsonObject schema, JsonObject root, int depth)
    {
        if (depth > MaxRefHops)
            return new JsonObject { ["type"] = "object" };

        var resolved = Resolve(schema, root, depth) is JsonObject target ? (JsonObject)target.DeepClone() : [];
        resolved.Remove("$ref");
        resolved.Remove("$schema");
        resolved.Remove("$id");
        resolved.Remove("$defs");
        resolved.Remove("definitions");

        foreach (var keyword in new[] { "properties", "patternProperties" })
        {
            if (resolved[keyword] is JsonObject members)
            {
                foreach (var name in members.Select(member => member.Key).ToList())
                {
                    if (members[name] is JsonObject member)
                        members[name] = Inline(member, root, depth + 1);
                }
            }
        }

        foreach (var keyword in new[] { "items", "additionalProperties" })
        {
            if (resolved[keyword] is JsonObject member)
                resolved[keyword] = Inline(member, root, depth + 1);
        }

        foreach (var keyword in new[] { "anyOf", "oneOf", "allOf" })
        {
            if (resolved[keyword] is JsonArray options)
            {
                for (var i = 0; i < options.Count; i++)
                {
                    if (options[i] is JsonObject option)
                        options[i] = Inline(option, root, depth + 1);
                }
            }
        }

        return resolved;
    }

    /// <summary>The node's text, or null when it is not a JSON string.</summary>
    /// <remarks>
    /// The chart's author writes the schema, so a description or a <c>$ref</c> of another type is a schema to read as
    /// it is, never a failure: <c>GetValue&lt;string&gt;</c> threw on one, which failed the whole inspect.
    /// </remarks>
    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonNode? Resolve(JsonNode? node, JsonObject root, int depth)
    {
        for (var hop = depth; hop <= MaxRefHops; hop++)
        {
            if (node is not JsonObject candidate || Text(candidate["$ref"]) is not { } pointer
                || !pointer.StartsWith("#/", StringComparison.Ordinal))
            {
                return node;
            }

            JsonNode? target = root;
            foreach (var segment in pointer[2..].Split('/', StringSplitOptions.RemoveEmptyEntries))
                target = (target as JsonObject)?[segment.Replace("~1", "/").Replace("~0", "~")];

            // What the reference sits beside — a description, a default — belongs to the property too.
            if (target is JsonObject definition)
            {
                var merged = (JsonObject)definition.DeepClone();
                foreach (var (key, value) in candidate.Where(member => member.Key != "$ref"))
                    merged[key] = value?.DeepClone();

                node = merged;
            }
            else
            {
                return null;
            }
        }

        return node;
    }

    // ── From values.yaml ──

    private static List<KeyValuePair<string, YamlNode>> Values(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));

            return stream.Documents.FirstOrDefault()?.RootNode is YamlMappingNode root
                ? [.. root.Children.Select(entry => new KeyValuePair<string, YamlNode>(
                    ((YamlScalarNode)entry.Key).Value ?? string.Empty, entry.Value))]
                : [];
        }
        catch (YamlException error)
        {
            throw new SourceInterfaceException($"values.yaml is not YAML: {error.Message}", error);
        }
    }

    /// <summary>A type from the value a chart gives: a map's members, a list's first item, a scalar's form.</summary>
    internal static JsonObject? Infer(YamlNode node) => node switch
    {
        YamlMappingNode { Children.Count: 0 } => new JsonObject { ["type"] = "object" },
        YamlMappingNode map => new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(map.Children.Select(entry => new KeyValuePair<string, JsonNode?>(
                ((YamlScalarNode)entry.Key).Value ?? string.Empty, Infer(entry.Value) ?? [])))
        },
        YamlSequenceNode { Children.Count: > 0 } list when Infer(list.Children[0]) is { } item =>
            new JsonObject { ["type"] = "array", ["items"] = item },
        YamlSequenceNode => new JsonObject { ["type"] = "array" },
        YamlScalarNode scalar => YamlJson.Scalar(scalar) switch
        {
            null => null,
            var value when value.TryGetValue<bool>(out _) => new JsonObject { ["type"] = "boolean" },
            var value when value.TryGetValue<long>(out _) => new JsonObject { ["type"] = "integer" },
            var value when value.TryGetValue<double>(out _) => new JsonObject { ["type"] = "number" },
            _ => new JsonObject { ["type"] = "string" }
        },
        _ => null
    };

    /// <summary>The value as JSON, as a default; null where it is null.</summary>
    internal static string? Json(YamlNode node) => YamlJson.Of(node)?.ToJsonString();

    /// <summary>
    /// What a chart says of its top-level values in comments: <c>## @param name description</c> (the readme generator's
    /// form), or the <c># -- description</c> lines helm-docs reads above a key.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Descriptions(string text)
    {
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        string? pending = null;

        foreach (var line in text.Split('\n').Select(entry => entry.TrimEnd('\r')))
        {
            if (ParamPattern().Match(line) is { Success: true } param)
            {
                if (!param.Groups["name"].Value.Contains('.'))
                    descriptions.TryAdd(param.Groups["name"].Value, param.Groups["text"].Value.Trim());

                continue;
            }

            if (HelmDocsPattern().Match(line) is { Success: true } start)
            {
                pending = start.Groups["text"].Value.Trim();
                continue;
            }

            if (pending is not null && ContinuationPattern().Match(line) is { Success: true } more)
            {
                pending = $"{pending} {more.Groups["text"].Value.Trim()}".Trim();
                continue;
            }

            if (pending is not null && TopLevelKeyPattern().Match(line) is { Success: true } key)
                descriptions.TryAdd(key.Groups["name"].Value, pending);

            pending = null;
        }

        return descriptions;
    }

    [GeneratedRegex(@"^##\s*@param\s+(?<name>\S+)\s+(?:\[[^\]]*\]\s*)?(?<text>.*)$")]
    private static partial Regex ParamPattern();

    [GeneratedRegex(@"^#\s*--\s?(?<text>.*)$")]
    private static partial Regex HelmDocsPattern();

    [GeneratedRegex(@"^#\s?(?<text>.*)$")]
    private static partial Regex ContinuationPattern();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9_][A-Za-z0-9_.-]*)\s*:")]
    private static partial Regex TopLevelKeyPattern();
}
