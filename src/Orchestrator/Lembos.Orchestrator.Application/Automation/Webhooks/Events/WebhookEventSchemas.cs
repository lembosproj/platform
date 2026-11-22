using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Lembos.Orchestrator.Application.Automation.Webhooks.Events;

/// <summary>
/// The event catalog's data as JSON Schema, one file per type and version: what a receiver validates against, and what
/// every event's <c>dataschema</c> names (ADR020).
/// </summary>
/// <remarks>
/// Exported to <c>contracts/events/</c> the way the GraphQL schema is exported to <c>contracts/</c>, and for the same
/// reason: it is the published contract, so a change to a record is a reviewed diff, and CI fails on a copy that is out
/// of date. It is derived from the records with the serializer options that the events are written with, so the schema
/// and the bytes cannot disagree.
/// </remarks>
public static class WebhookEventSchemas
{
    public const string DefaultOutput = "contracts/events";

    private const string Command = "event-schemas";

    /// <summary>
    /// Handles <c>event-schemas export [--output directory]</c> when that is what the host was started for, writing a
    /// file per type and removing any the catalog no longer has.
    /// </summary>
    /// <returns>
    /// Whether the arguments were that command; the host then exits with <paramref name="exitCode"/>.
    /// </returns>
    public static bool TryExport(string[] args, out int exitCode)
    {
        exitCode = 0;

        if (args.Length == 0 || !string.Equals(args[0], Command, StringComparison.Ordinal))
            return false;

        if (args.Length < 2 || !string.Equals(args[1], "export", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: {Command} export [--output <directory>]");
            exitCode = 2;
            return true;
        }

        var output = DefaultOutput;

        for (var i = 2; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--output", StringComparison.Ordinal) && i + 1 < args.Length)
                output = args[++i];
        }

        Directory.CreateDirectory(output);
        var rendered = Render();

        foreach (var stale in Directory.EnumerateFiles(output, "*.schema.json")
                     .Where(path => !rendered.ContainsKey(Path.GetFileName(path))))
        {
            File.Delete(stale);
        }

        foreach (var (file, schema) in rendered)
            File.WriteAllText(Path.Combine(output, file), schema);

        Console.WriteLine($"Wrote {rendered.Count} event schemas to {output}");
        return true;
    }

    /// <summary>Every type's schema as its file holds it, by file name.</summary>
    public static IReadOnlyDictionary<string, string> Render() =>
        WebhookEventCatalog.All.ToDictionary(definition => definition.SchemaFile, Render, StringComparer.Ordinal);

    /// <summary>One schema as the file holds it: indented, LF line endings, one trailing newline.</summary>
    public static string Render(WebhookEventDefinition definition) =>
        Build(definition).ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }) + "\n";

    public static JsonObject Build(WebhookEventDefinition definition)
    {
        var schema = (JsonObject)WebhookEnvelopeWriter.Json.GetJsonSchemaAsNode(
            definition.Payload,
            new JsonSchemaExporterOptions
            {
                TreatNullObliviousAsNonNullable = true,
                TransformSchemaNode = Describe
            });

        schema.Remove("description");
        schema.Insert(0, "$schema", "https://json-schema.org/draft/2020-12/schema");
        schema.Insert(1, "$id", definition.DataSchema);
        schema.Insert(2, "title", definition.Type);
        schema.Insert(3, "description", $"{DescriptionOf(definition.Payload) ?? definition.Description} Version {definition.Version}.");

        return schema;
    }

    /// <summary>A field's own description where it has one, else what its type says it is.</summary>
    private static JsonNode Describe(JsonSchemaExporterContext context, JsonNode node)
    {
        if (node is not JsonObject schema)
            return node;

        var description = context.PropertyInfo?.AttributeProvider is { } property
            ? property.GetCustomAttributes(typeof(DescriptionAttribute), inherit: true).OfType<DescriptionAttribute>()
                .FirstOrDefault()?.Description
            : null;

        description ??= DescriptionOf(context.TypeInfo.Type);

        if (description is null)
            return schema;

        if (schema.ContainsKey("description"))
            schema["description"] = description;
        else
            schema.Insert(0, "description", description);

        return schema;
    }

    private static string? DescriptionOf(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type).GetCustomAttribute<DescriptionAttribute>()?.Description;
}
