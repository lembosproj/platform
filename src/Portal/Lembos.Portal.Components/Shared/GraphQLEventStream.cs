using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Reads a GraphQL subscription over Server-Sent Events.
/// </summary>
/// <remarks>
/// <b>Written by hand, not generated, so that the caller learns the moment the server accepts.</b> Both subscriptions
/// are in the internal schema. The Portal's watcher opens each one once per key per pod, and a hub shares it with
/// every page (ADR009). A hub reads the store again when the server accepts, through <c>opened</c>, which is called
/// when the response headers arrive. So nothing is lost between what a page read and what the stream sends. The
/// generated client can also carry a subscription over SSE, through a transport profile, but its observable does not
/// say when the server accepts. A hub would then have to read before it subscribes and risk the gap, or wait for a
/// first event, which a quiet apply may not send for minutes.
/// <para>
/// SSE and not a WebSocket, because SSE is an ordinary POST through the same handler chain as every other Orchestrator
/// call. So each request presents the watcher's current token. A socket presents a token when it connects and keeps
/// it. These are still ordinary GraphQL subscriptions, and Hot Chocolate chooses the format from the <c>Accept</c>
/// header.
/// </para>
/// <para>
/// Shared by the two subscriptions: a run's transcript, and the entity activity that pages follow. They differ only
/// in the document and the shape they parse. A second copy would only be the first one with fewer comments.
/// </para>
/// </remarks>
[UnsupportedOSPlatform("browser")]
internal static class GraphQLEventStream
{
    /// <param name="clientName">
    /// The named client to send the request with. The host gives it the address and the token.
    /// </param>
    /// <param name="field">The subscription's root field, which is what carries the payload.</param>
    /// <param name="read">Turns one payload into whatever the caller wants, or null to skip it.</param>
    /// <param name="opened">
    /// Called once the server has accepted the subscription. From that moment nothing is missed, so a reader that
    /// reconnects can then safely read again what it may have missed while it was away.
    /// </param>
    public static async IAsyncEnumerable<T> ReadAsync<T>(
        IHttpClientFactory factory,
        string clientName,
        ILogger logger,
        string document,
        object variables,
        string field,
        Func<JsonElement, T?> read,
        [EnumeratorCancellation] CancellationToken ct,
        Action? opened = null)
        where T : class
    {
        using var client = factory.CreateClient(clientName);

        // No timeout: an apply runs for as long as it runs, and the default hundred seconds would close
        // the stream in the middle of the part worth watching. The caller's token is what ends it.
        client.Timeout = Timeout.InfiniteTimeSpan;

        using var request = new HttpRequestMessage(HttpMethod.Post, string.Empty)
        {
            Content = JsonContent.Create(new { query = document, variables })
        };

        // What selects the streaming format. Without it the server answers a subscription with a single
        // JSON document and closes, which reads as a run that produced one empty result.
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogWarning(failure, "Could not open the {Field} subscription.", field);
            yield break;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "The Orchestrator refused the {Field} subscription: {Status}.",
                    field, response.StatusCode);

                yield break;
            }

            opened?.Invoke();

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);

            // An SSE event is a run of `field: value` lines ended by a blank one. Only `data` carries
            // anything here; `event: complete` arrives as an empty data payload and ends the stream, which
            // the null read below reaches anyway when the server closes.
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);

                if (line is null)
                    break;

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                    continue;

                if (Payload(line["data:".Length..].Trim(), field, logger) is { } payload
                    && read(payload) is { } value)
                {
                    yield return value;
                }
            }
        }
    }

    /// <summary>
    /// One event's data, or null when the event holds nothing that this caller can use.
    /// </summary>
    /// <remarks>
    /// Malformed payloads are dropped, not thrown. This is a view of something in progress, and a parse failure on one
    /// event should lose only that event, not the rest of the run.
    /// </remarks>
    private static JsonElement? Payload(string payload, string field, ILogger logger)
    {
        if (payload.Length == 0)
            return null;

        try
        {
            using var document = JsonDocument.Parse(payload);

            // A GraphQL error arrives in the same envelope as data. Reported once, and the stream is left
            // to end on its own — the server closes it after an error.
            if (document.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Array
                && errors.GetArrayLength() > 0)
            {
                logger.LogWarning("The {Field} subscription reported: {Errors}", field, errors.ToString());
                return null;
            }

            return document.RootElement.TryGetProperty("data", out var data)
                   && data.TryGetProperty(field, out var value)
                // Cloned: the document is disposed on the way out of this method, and an element read
                // afterwards would be reading freed memory.
                ? value.Clone()
                : null;
        }
        catch (JsonException failure)
        {
            logger.LogDebug(failure, "Could not read a {Field} event.", field);
            return null;
        }
    }
}
