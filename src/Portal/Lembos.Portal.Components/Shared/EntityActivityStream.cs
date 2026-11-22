using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One upstream subscription to what changes under a key.
/// </summary>
/// <remarks>
/// Only the <see cref="EntityActivityHub"/> opens it, once per key per pod. A page follows through the hub, and that
/// keeps the number of connections down to the keys that somebody on this pod is showing.
/// </remarks>
[UnsupportedOSPlatform("browser")]
public interface IEntityActivityStream
{
    /// <param name="key">Subscription key.</param>
    /// <param name="opened">Called once the server has accepted the subscription.</param>
    /// <param name="ct">Cancellation token.</param>
    IAsyncEnumerable<EntityActivity> WatchAsync(ActivityKey key, Action opened, CancellationToken ct);
}

/// <inheritdoc cref="IEntityActivityStream"/>
/// <remarks>
/// <see cref="GraphQLEventStream"/> describes the transport, and why it is Server-Sent Events and not a WebSocket. This
/// class holds the document and the shape it parses. It travels as the Portal's own watcher account, not as the
/// signed-in person, because the announcement is only an opaque id, a type and a concurrency token. Every read that it
/// causes is still made as the person (ADR013).
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class EntityActivityStream(
    IHttpClientFactory factory,
    ILogger<EntityActivityStream> logger) : IEntityActivityStream
{
    /// <summary>
    /// The registered client's name, so that the host configures the address and the watcher's token in one place.
    /// </summary>
    public const string ClientName = "entity-activity";

    /// <summary>
    /// The document, written here rather than generated.
    /// </summary>
    /// <remarks>
    /// Not the generated client's document, for the reason that <see cref="GraphQLEventStream"/> gives: the hub needs
    /// to know the moment the server accepts. So the compiler checks nothing here. <c>SubscriptionDocumentTests</c>
    /// checks it against the internal schema instead.
    /// </remarks>
    internal const string Document =
        """
        subscription OnEntityActivity($entityId: UUID, $entityType: String) {
          onEntityActivity(entityId: $entityId, entityType: $entityType) {
            id
            type
            change
            concurrencyToken
            at
          }
        }
        """;

    public IAsyncEnumerable<EntityActivity> WatchAsync(ActivityKey key, Action opened, CancellationToken ct) =>
        GraphQLEventStream.ReadAsync(
            factory, ClientName, logger, Document,
            new { entityId = key.EntityId, entityType = key.EntityType },
            "onEntityActivity",
            activity => new EntityActivity(
                activity.GetProperty("id").GetGuid(),
                activity.GetProperty("type").GetString() ?? string.Empty,
                activity.GetProperty("change").GetString() ?? string.Empty,
                activity.GetProperty("concurrencyToken").GetInt64(),
                activity.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.String
                    ? at.GetDateTimeOffset()
                    : DateTimeOffset.MinValue),
            ct,
            opened);
}
