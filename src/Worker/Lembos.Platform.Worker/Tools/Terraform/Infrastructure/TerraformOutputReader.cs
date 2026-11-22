using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Workflows.Inspection;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Reads what <c>terraform output -json</c> printed, into the shape the record keeps a group's outputs in.
/// </summary>
internal static class TerraformOutputReader
{
    /// <summary>
    /// Terraform's output JSON, reduced to the name/value shape the record stores.
    /// </summary>
    /// <remarks>
    /// <c>terraform output -json</c> wraps each value in an object carrying its type and its sensitivity, and
    /// storing that wrapper would make every consumer unwrap it. The sensitivity is kept separately rather than
    /// dropped with the rest of the wrapper — see <see cref="SensitiveNames"/>.
    /// </remarks>
    public static string Flatten(string outputsJson)
    {
        if (string.IsNullOrWhiteSpace(outputsJson))
            return "{}";

        using var document = JsonDocument.Parse(outputsJson);

        var flattened = document.RootElement.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.TryGetProperty("value", out var value)
                ? value.Clone()
                : property.Value.Clone());

        return JsonSerializer.Serialize(flattened);
    }

    /// <summary>
    /// Each output's type as Terraform reported it beside its value, as JSON Schema, by output name. An output whose
    /// type this reader does not know, or whose type is <c>dynamic</c>, is left out.
    /// </summary>
    /// <remarks>
    /// <b>The only place a module says an output's type.</b> An <c>output</c> block declares no type, so a version's
    /// row has no type until somebody writes one. The types an apply reports are kept with the values, for the
    /// instance's page and for the next draft's import to offer (ADR018). A sensitive output's type is kept too,
    /// because the type says nothing about the value.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Types(string outputsJson)
    {
        if (string.IsNullOrWhiteSpace(outputsJson) || JsonNode.Parse(outputsJson) is not JsonObject outputs)
            return new Dictionary<string, string>();

        return outputs
            .Where(output => output.Value is JsonObject wrapped && wrapped.ContainsKey("type"))
            .Select(output => (output.Key, Schema: TerraformTypes.FromJsonType(output.Value!["type"])))
            .Where(output => output.Schema is not null)
            .ToDictionary(output => output.Key, output => output.Schema!.ToJsonString(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The outputs terraform marked sensitive.
    /// </summary>
    /// <remarks>
    /// <b>The module author's answer.</b> This reader takes it from Terraform, rather than letting later code guess
    /// from the name, because guessing is wrong in both directions. It masks <c>key_arn</c>, which is a public
    /// identifier, and shows a token whose output happened to be called <c>bootstrap</c>.
    /// </remarks>
    public static IReadOnlyList<string> SensitiveNames(string outputsJson)
    {
        if (string.IsNullOrWhiteSpace(outputsJson))
            return [];

        using var document = JsonDocument.Parse(outputsJson);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return [];

        return
        [
            .. document.RootElement.EnumerateObject()
                .Where(property =>
                    property.Value.ValueKind == JsonValueKind.Object
                    && property.Value.TryGetProperty("sensitive", out var sensitive)
                    && sensitive.ValueKind == JsonValueKind.True)
                .Select(property => property.Name)
        ];
    }
}
