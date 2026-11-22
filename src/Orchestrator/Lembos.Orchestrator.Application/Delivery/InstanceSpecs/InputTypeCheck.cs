using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// Whether a literal satisfies the type of the input it fills, judged against the whole of JSON Schema
/// Draft 2020-12 — the dialect an input's type is written in.
/// </summary>
/// <remarks>
/// This lives in the application layer rather than beside the vocabulary it belongs to, because it needs a JSON Schema
/// validator and the domain project carries no third-party packages. Keeping that true is worth one file in the wrong
/// layer. An aggregate that referenced a schema library would make the model's rules depend on another project's
/// release schedule.
/// <para>
/// <b>System.Text.Json cannot do this.</b> Its <c>System.Text.Json.Schema</c> namespace exports a schema <i>from</i> a
/// CLR type. The library has no way to validate an instance against a schema. A blueprint's parameters schema is a
/// document that an author writes, deliberately not a type the platform could have a class for. So generating a
/// schema goes in the wrong direction.
/// </para>
/// </remarks>
internal static class InputTypeCheck
{
    /// <summary>
    /// Keywords that belong to the document rather than to any one property, and so have to travel
    /// with a property lifted out of it.
    /// </summary>
    /// <remarks>
    /// Without them a property whose schema is <c>{"items": {"$ref": "#/$defs/port"}}</c> refers to
    /// nothing once separated from the document that defines <c>$defs</c> — the reference fails to
    /// resolve, and a check that quietly passed those would be wrong about valid documents.
    /// <para>
    /// <c>definitions</c> is the pre-2019 spelling. It is carried because a chart that was not written for this
    /// model may be written against an older draft. <c>$schema</c> travels too, but through <see cref="Dialect"/>,
    /// because it needs a default rather than only a copy.
    /// </para>
    /// </remarks>
    private static readonly string[] DocumentScoped = ["$defs", "definitions"];

    /// <summary>
    /// The dialect asserted over a document that declares none.
    /// </summary>
    /// <remarks>
    /// This is not about tidiness. A schema with no <c>$schema</c> gives the validator no vocabulary to judge by,
    /// and the validator then constrains nothing. Every literal would be accepted. That is worse than no check at
    /// all, because it is silent.
    /// <para>
    /// Asserting this dialect is not a guess. Draft 2020-12 is the dialect this platform documents, and a 2020-12
    /// validator ignores the <c>x-lembos-*</c> annotations (ADR018).
    /// </para>
    /// </remarks>
    private const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    private static readonly EvaluationOptions Options = new()
    {
        // Every failing subschema, not just the outermost verdict. The root only ever says the
        // value did not match, which is true and tells an author nothing.
        OutputFormat = OutputFormat.List,

        // The provenance keywords are unknown to any validator, which is the whole reason they are
        // extension keywords. Left alone rather than treated as errors, as the specification intends.
        AddAnnotationForUnknownKeywords = false
    };

    /// <summary>
    /// Explains why <paramref name="literalJson"/> cannot be the value of <paramref name="valueName"/>,
    /// or returns null when the schema permits it.
    /// </summary>
    /// <param name="parametersSchemaJson">A document whose <c>properties</c> name the input.</param>
    /// <param name="valueName">
    /// The property the value fills, possibly a dotted path into it — <c>ingress.host</c>.
    /// </param>
    /// <param name="literalJson">The value, as written.</param>
    /// <remarks>
    /// It returns null wherever it cannot form a judgement: an unparseable schema, a path the document does not
    /// describe, or a reference it cannot follow. Being incomplete is acceptable. Being confidently wrong about a
    /// valid document is not, because that teaches people to work around the check. A path the schema does not name
    /// is a normal case rather than an error: <c>additionalProperties</c> is open by default, so a member that the
    /// schema does not describe may be perfectly valid.
    /// </remarks>
    public static string? Explain(string? parametersSchemaJson, string valueName, string literalJson)
    {
        if (string.IsNullOrWhiteSpace(parametersSchemaJson))
            return null;

        try
        {
            if (JsonNode.Parse(parametersSchemaJson) is not JsonObject root)
                return null;

            if (Locate(root, valueName) is not JsonObject property)
                return null;

            using var literal = JsonDocument.Parse(literalJson);

            var results = JsonSchema
                .FromText(Standalone(property, root).ToJsonString())
                .Evaluate(literal.RootElement, Options);

            return results.IsValid ? null : Describe(results);
        }
        catch (Exception error)
            when (error is JsonException or JsonSchemaException or RefResolutionException)
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Explain(string?, string, string)"/> against one input's type with the blueprint's limits written
    /// into it (ADR014), addressed by the value's own name. For example, <c>ingress.host</c> is judged against the
    /// <c>host</c> member of <c>ingress</c>'s type.
    /// </summary>
    public static string? Explain(InputDefinition input, string valueName, string literalJson) =>
        Explain(input.Name, input.CheckedTypeSchema, valueName, literalJson);

    /// <summary>
    /// <see cref="Explain(string?, string, string)"/> against a type alone, addressed from the input's name. A value
    /// that a limit allows is checked this way, because the limit itself is what is being written.
    /// </summary>
    public static string? Explain(string inputName, string? typeSchema, string valueName, string literalJson)
    {
        if (string.IsNullOrWhiteSpace(typeSchema))
            return null;

        try
        {
            var document = new JsonObject
            {
                ["properties"] = new JsonObject { [inputName] = JsonNode.Parse(typeSchema) }
            };

            return Explain(document.ToJsonString(), valueName, literalJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="literalJson"/> actually supplies a value at <paramref name="memberPath"/>. The empty
    /// path means the literal itself.
    /// </summary>
    /// <remarks>
    /// This makes a rule about one member of an object a rule about that member, rather than about
    /// the object it sits in. A literal <c>{"enabled": true}</c> written over an <c>ingress</c>
    /// whose <c>host</c> is a template has not replaced the template, so a check that read the
    /// property as a whole would refuse a value that changed nothing it cares about.
    /// <para>
    /// An explicit <c>null</c> counts as not supplied: it is how JSON says "no value", and reading
    /// it as a value would make clearing a member the same action as pinning it.
    /// </para>
    /// </remarks>
    public static bool Fills(string literalJson, string memberPath)
    {
        try
        {
            var node = JsonNode.Parse(literalJson);

            foreach (var segment in ValuePath.Parse(memberPath))
            {
                var member = segment.Index is { } index
                    ? node is JsonArray items && index < items.Count ? items[index] : null
                    : node is JsonObject members ? members[segment.Member!] : null;

                if (member is null)
                    return false;

                node = member;
            }

            return node is not null;
        }
        catch (JsonException)
        {
            // Unparseable, so it fills nothing this could name. The literal has already been
            // refused by the type check, and saying so twice helps nobody.
            return false;
        }
    }

    /// <summary>
    /// The sub-schema a value fills, or null where the document stops describing things before the
    /// path runs out.
    /// </summary>
    private static JsonNode? Locate(JsonObject root, string valueName)
    {
        JsonNode? node = root;

        foreach (var segment in ValuePath.Parse(valueName))
        {
            // A member is one of the object's properties; an item is what the list's items are.
            var next = node is not JsonObject current
                ? null
                : segment.IsIndex
                    ? current["items"]
                    : current["properties"] is JsonObject members ? members[segment.Member!] : null;

            if (next is null)
                return null;

            node = next;
        }

        // An empty name would otherwise hand back the whole document, which is not a property.
        return ReferenceEquals(node, root) ? null : node;
    }

    /// <summary>
    /// The property's schema as a document in its own right, carrying the parts of its parent that
    /// a reference inside it may still need.
    /// </summary>
    /// <remarks>
    /// The alternative is to embed the whole document under an <c>$id</c> and point a <c>$ref</c> into it. That
    /// looks like the more correct technique but is not, because the library registers every <c>$id</c> in a
    /// process-wide registry. A fixed id makes the second blueprint
    /// resolve to the first one's document, and a generated id leaks an entry per evaluation.
    /// Copying three keywords has neither problem.
    /// </remarks>
    private static JsonObject Standalone(JsonObject property, JsonObject root)
    {
        var standalone = (JsonObject)property.DeepClone();

        foreach (var keyword in DocumentScoped)
        {
            // Never overwritten: a property that declares its own wins, because it is the more
            // specific statement and the author wrote it there deliberately.
            if (standalone[keyword] is null && root[keyword] is { } carried)
                standalone[keyword] = carried.DeepClone();
        }

        standalone["$schema"] ??= root["$schema"]?.DeepClone() ?? Dialect;

        return standalone;
    }

    /// <summary>
    /// The failures, as a sentence. Every level is read rather than only the innermost, because the outer levels say
    /// where the failure is: <i>which</i> item of an array failed, before <i>why</i>.
    /// </summary>
    private static string Describe(EvaluationResults results)
    {
        var reasons = Flatten(results)
            .Where(result => result is { IsValid: false, Errors.Count: > 0 })
            .SelectMany(result => result.Errors!.Select(error => error.Value))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();

        return reasons.Count == 0
            ? "the value does not satisfy the blueprint's schema for it"
            : string.Join("; ", reasons);
    }

    private static IEnumerable<EvaluationResults> Flatten(EvaluationResults results)
    {
        yield return results;

        foreach (var nested in (results.Details ?? []).SelectMany(Flatten))
            yield return nested;
    }

    /// <summary>
    /// The literal with a stand-in of the part's type at each part that a separate, non-literal value answers. So the
    /// literal's shape is checked as the resolver will build it. Null when no part is answered separately.
    /// </summary>
    public static string? WithParts(InputDefinition input, InputValue value, IReadOnlyList<InputValue> values)
    {
        var parts = values.Where(other => other.Expression is not LiteralExpression && other.Name != value.Name && ValuePath.IsUnder(other.Name, value.Name)).ToList();

        if (parts.Count == 0 || ParseOrNull((value.Expression as LiteralExpression)?.Json) is not { } root)
            return null;

        var type = ParseOrNull(input.TypeSchema);
        var prefix = ValuePath.Parse(value.Name).Count;

        foreach (var part in parts)
        {
            var segments = ValuePath.Parse(part.Name);
            var schema = type;

            foreach (var segment in segments.Skip(1))
                schema = segment.IsIndex ? schema?["items"] : schema?["properties"]?[segment.Member!];

            var node = root;

            for (var index = prefix; index < segments.Count - 1 && node is not null; index++)
            {
                node = segments[index].Index is { } at
                    ? node is JsonArray list && at < list.Count ? list[at] : null
                    : node is JsonObject fields ? fields[segments[index].Member!] : null;
            }

            var standIn = StandIn(schema);

            switch (segments[^1])
            {
                case { Member: { } member } when node is JsonObject parent && parent[member] is null:
                    parent[member] = standIn;
                    break;
                case { Index: { } at } when node is JsonArray list && at < list.Count && list[at] is null:
                    list[at] = standIn;
                    break;
            }
        }

        return root.ToJsonString();
    }

    /// <summary>A value of a schema's type, standing in for one only known where it runs.</summary>
    private static JsonNode? StandIn(JsonNode? schema) =>
        schema?["enum"] is JsonArray { Count: > 0 } choices
            ? choices[0]?.DeepClone()
            : schema?["type"]?.ToString() switch
            {
                "string" => JsonValue.Create(""),
                "integer" or "number" => JsonValue.Create(0),
                "boolean" => JsonValue.Create(false),
                "array" => new JsonArray(),
                "object" => new JsonObject(),
                _ => null
            };

    private static JsonNode? ParseOrNull(string? json)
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
}
