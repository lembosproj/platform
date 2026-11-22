using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// The fields that a chart's extract outputs read from the objects the chart installed. Each object is read once, as it
/// is now, and each output's path is walked in that one reading (ADR014). Nothing is run but a read.
/// </summary>
/// <remarks>
/// Once per object, not once per output: a controller writes an object's status after Helm returns, so two reads of one
/// object a moment apart can see two versions of it, and the outputs of one apply would mix fields from both.
/// </remarks>
internal static class ObjectExtractions
{
    /// <summary>
    /// Each output's value, by its name, and a line per output saying what was read or why nothing was. A value that is
    /// not there is left out, never sent empty, so a consumer is told it is missing.
    /// </summary>
    public static Task<(JsonObject Values, IReadOnlyList<string> Lines)> ReadAsync(
        KubeApi api, string releaseNamespace, IReadOnlyList<ObjectExtraction> extractions, CancellationToken ct) =>
        ReadAsync(extractions, (extraction, token) => ReadObjectAsync(api, releaseNamespace, extraction, token), ct);

    /// <summary>As above, with each object read by <paramref name="read"/>, once for all the outputs that name it.</summary>
    internal static async Task<(JsonObject Values, IReadOnlyList<string> Lines)> ReadAsync(
        IReadOnlyList<ObjectExtraction> extractions,
        Func<ObjectExtraction, CancellationToken, Task<ObjectReading>> read,
        CancellationToken ct)
    {
        var values = new JsonObject();
        var lines = new List<string>();
        var readings = new Dictionary<(string ApiVersion, string Kind, string Name), ObjectReading>();

        foreach (var extraction in extractions)
        {
            var key = (extraction.ApiVersion, extraction.Kind, extraction.Name);

            if (!readings.TryGetValue(key, out var reading))
                readings[key] = reading = await read(extraction, ct);

            if (reading.Found is not { } found)
            {
                lines.Add($"'{extraction.Output}' was not read: {reading.Missing}");
                continue;
            }

            var what = $"{extraction.Kind} '{extraction.Name}'";

            if (At(found, extraction.Segments) is not { } value)
            {
                lines.Add($"'{extraction.Output}' was not read: {what} has nothing at {extraction.Path} yet.");
                continue;
            }

            values[extraction.Output] = value.DeepClone();
            lines.Add($"'{extraction.Output}' read from {what} at {extraction.Path}.");
        }

        return (values, lines);
    }

    /// <summary>One object as the cluster serves it now, or why it could not be read.</summary>
    private static async Task<ObjectReading> ReadObjectAsync(
        KubeApi api, string releaseNamespace, ObjectExtraction extraction, CancellationToken ct)
    {
        if (await api.ResourceOfAsync(extraction.ApiVersion, extraction.Kind, ct) is not { } resource)
            return ObjectReading.Not($"the cluster serves no {extraction.Kind} in {extraction.ApiVersion}.");

        try
        {
            return await api.GetAsync(resource.PathOf(resource.Namespaced ? releaseNamespace : null, extraction.Name), ct)
                is { } found
                ? new ObjectReading(found, null)
                : ObjectReading.Not($"there is no {extraction.Kind} '{extraction.Name}'.");
        }
        catch (InvalidOperationException refused)
        {
            return ObjectReading.Not(refused.Message);
        }
    }

    /// <summary>The field the segments lead to; null where any step finds nothing.</summary>
    internal static JsonNode? At(JsonNode? node, IReadOnlyList<ObjectPathStep> segments)
    {
        foreach (var segment in segments)
        {
            node = segment.Index is { } index
                ? node is JsonArray items && index < items.Count ? items[index] : null
                : node is JsonObject fields ? fields[segment.Member!] : null;

            if (node is null)
                return null;
        }

        return node;
    }
}

/// <summary>An object as it was read, or, when <see cref="Found"/> is null, why it was not.</summary>
internal readonly record struct ObjectReading(JsonObject? Found, string? Missing)
{
    public static ObjectReading Not(string why) => new(null, why);
}
