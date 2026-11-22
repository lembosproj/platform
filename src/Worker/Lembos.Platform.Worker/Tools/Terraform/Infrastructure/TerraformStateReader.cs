using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// What a module's state holds, as <c>show -json</c> renders it: each resource that Terraform manages, with its
/// attributes. It is read from a state after an apply, and from a refresh-only plan's <c>prior_state</c>.
/// </summary>
/// <remarks>
/// <b>Sensitive values never leave.</b> The document holds them too, marked by <c>sensitive_values</c>. An attribute
/// that is marked there anywhere inside it is named as sensitive, and its value is not kept. This matches Terraform,
/// which prints "(sensitive value)" for it.
/// </remarks>
internal static class TerraformStateReader
{
    /// <summary>
    /// What a deployment left standing: each resource its state holds, bounded as a report keeps them.
    /// </summary>
    /// <param name="stateJson">The state, as <c>show -json</c> renders it with no plan named.</param>
    /// <returns>What stands, or null for a document that this reader cannot read.</returns>
    public static (IReadOnlyList<StandingResource> Listed, int Omitted)? Standing(string? stateJson)
    {
        if (string.IsNullOrWhiteSpace(stateJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(stateJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            // A state with no resources at all is rendered with no values, rather than an empty module: nothing stands.
            return StandingResource.Bounded(Managed(document.RootElement)
                .Select(resource => new StandingResource(resource.Address, resource.Values, resource.Sensitive)));
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every resource in a state that Terraform manages — not a data source, which it only reads — in the root module
    /// and every module under it. Each comes with what it holds, without its sensitive attributes.
    /// </summary>
    /// <param name="state">
    /// A state document, or a plan's <c>prior_state</c>: an object whose <c>values</c> hold the root module.
    /// </param>
    public static IReadOnlyList<(string Address, string? Values, IReadOnlyList<string> Sensitive)> Managed(JsonElement state)
    {
        if (!state.TryGetProperty("values", out var values) || !values.TryGetProperty("root_module", out var root))
            return [];

        List<(string, string?, IReadOnlyList<string>)> managed = [];
        Collect(root, managed);
        return managed;

        static void Collect(JsonElement module, List<(string, string?, IReadOnlyList<string>)> into)
        {
            if (module.TryGetProperty("resources", out var resources))
            {
                foreach (var resource in resources.EnumerateArray())
                {
                    if (Text(resource, "mode") != "managed" || Text(resource, "address") is not { Length: > 0 } address)
                        continue;

                    var held = Attributes(Read(resource, "values"));
                    var sensitive = SensitiveIn(held.Keys, Read(resource, "sensitive_values"));
                    var shown = held.Where(attribute => attribute.Value.ValueKind != JsonValueKind.Null).Select(attribute => attribute.Key);

                    into.Add((address, Side(held, shown, sensitive), Masked(shown, sensitive)));
                }
            }

            if (module.TryGetProperty("child_modules", out var children))
            {
                foreach (var child in children.EnumerateArray())
                    Collect(child, into);
            }
        }
    }

    /// <summary>
    /// The named attributes of one side as a JSON object, without the sensitive ones. It is null when the object would
    /// be longer than a side may be. The log holds it then.
    /// </summary>
    public static string? Side(Dictionary<string, JsonElement> values, IEnumerable<string> names, ISet<string> sensitive)
    {
        var side = new JsonObject();

        foreach (var name in names.Where(name => !sensitive.Contains(name)))
            side[name] = values.TryGetValue(name, out var value) ? JsonNode.Parse(value.GetRawText()) : null;

        var json = side.ToJsonString();
        return json.Length <= PlannedChangeList.MaxValues ? json : null;
    }

    public static IReadOnlyList<string> Masked(IEnumerable<string> names, ISet<string> sensitive) =>
        [.. names.Where(sensitive.Contains).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The top-level attributes that either side marks sensitive anywhere inside them. A side marked sensitive as a
    /// whole, which Terraform writes as <c>true</c>, marks every one of <paramref name="attributes"/>.
    /// </summary>
    /// <remarks>
    /// Terraform writes a side's marks as an object, as <c>true</c> when the whole value is sensitive, or as
    /// <c>false</c> when the side is null. Reading only the object form would show every value of a resource marked
    /// sensitive as a whole, so the masking errs towards hiding.
    /// </remarks>
    /// <param name="attributes">Every attribute either side holds.</param>
    public static HashSet<string> SensitiveIn(IEnumerable<string> attributes, params JsonElement?[] marks)
    {
        var sensitive = new HashSet<string>(StringComparer.Ordinal);

        foreach (var mark in marks)
        {
            if (mark is { ValueKind: JsonValueKind.True })
            {
                sensitive.UnionWith(attributes);
                continue;
            }

            if (mark is not { ValueKind: JsonValueKind.Object } marked)
                continue;

            foreach (var attribute in marked.EnumerateObject().Where(attribute => MarksAnything(attribute.Value)))
                sensitive.Add(attribute.Name);
        }

        return sensitive;
    }

    public static Dictionary<string, JsonElement> Attributes(JsonElement? values) =>
        values is { ValueKind: JsonValueKind.Object } found
            ? found.EnumerateObject().ToDictionary(attribute => attribute.Name, attribute => attribute.Value.Clone(), StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    public static JsonElement? Read(JsonElement change, string side) =>
        change.TryGetProperty(side, out var value) ? value : null;

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool MarksAnything(JsonElement mark) => mark.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Object => mark.EnumerateObject().Any(member => MarksAnything(member.Value)),
        JsonValueKind.Array => mark.EnumerateArray().Any(MarksAnything),
        _ => false
    };
}
