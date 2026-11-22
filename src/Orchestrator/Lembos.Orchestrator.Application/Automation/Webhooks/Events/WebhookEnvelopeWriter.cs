using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Lembos.Core;

namespace Lembos.Orchestrator.Application.Automation.Webhooks.Events;

/// <summary>
/// An event as a webhook is sent it: CloudEvents 1.0 in structured JSON, which is the request's whole body (ADR020).
/// </summary>
/// <remarks>
/// It is written once, when the event is owed, and kept as the bytes that are sent. So its signature, its id and its
/// time are those of the event, however many times it is sent.
/// </remarks>
public static class WebhookEnvelopeWriter
{
    /// <summary>
    /// How the data is written and how its schema is exported. One definition serves both, so the two cannot disagree.
    /// Names are camelCase, and every field is present: a null is written as null, so every event of a type has the
    /// same shape to read.
    /// </summary>
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    /// <param name="source">The Portal's origin: where every event says it comes from.</param>
    /// <param name="subject">What it is about, as <c>&lt;entity type&gt;/&lt;id&gt;</c>.</param>
    public static string Write(
        string eventId,
        WebhookEventDefinition definition,
        string source,
        string subject,
        DateTimeOffset time,
        object data)
    {
        if (data.GetType() != definition.Payload)
            throw new InvalidOperationException($"{definition.Type} carries {Article.Before(definition.Payload.Name)}, not {Article.Before(data.GetType().Name)}.");

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("specversion", "1.0");
            writer.WriteString("id", eventId);
            writer.WriteString("source", source);
            writer.WriteString("type", definition.Type);
            writer.WriteString("subject", subject);
            writer.WriteString("time", time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            writer.WriteString("datacontenttype", "application/json");
            writer.WriteString("dataschema", definition.DataSchema);
            writer.WritePropertyName("data");
            JsonSerializer.Serialize(writer, data, definition.Payload, Json);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
