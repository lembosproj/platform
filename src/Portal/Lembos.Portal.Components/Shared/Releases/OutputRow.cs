using System.Text.Json;

namespace Lembos.Portal.Components.Shared.Releases;

/// <summary>
/// One published output: the name that references read it by, and its value as JSON.
/// </summary>
/// <param name="Sensitive">
/// Whether the value must be masked. Terraform marks its own sensitive outputs and the platform carries
/// that through, so this is the module author's judgement rather than a guess made from the name.
/// </param>
public sealed record OutputRow(string Name, string Json, bool Sensitive = false)
{
    /// <summary>What one run emitted, as the name/JSON pairs the outputs table renders.</summary>
    /// <param name="outputs">The run's outputs as the server stores them: one JSON object, or nothing.</param>
    /// <param name="sensitive">The names the tool marked sensitive.</param>
    public static IReadOnlyList<OutputRow> Parse(string? outputs, IReadOnlyList<string> sensitive)
    {
        if (string.IsNullOrEmpty(outputs))
            return [];

        try
        {
            using var document = JsonDocument.Parse(outputs);

            return document.RootElement.ValueKind != JsonValueKind.Object
                ? []
                :
                [
                    .. document.RootElement.EnumerateObject()
                        .Select(property => new OutputRow(
                            property.Name,
                            property.Value.GetRawText(),
                            sensitive.Contains(property.Name, StringComparer.Ordinal)))
                ];
        }
        catch (JsonException)
        {
            // Stored content this page cannot read is a fact about what the platform is holding, and
            // hiding it would leave the reader unable to act on it. Masked, because a value the page
            // cannot parse is also a value it cannot judge.
            return [new OutputRow("outputs", outputs, Sensitive: true)];
        }
    }
}
