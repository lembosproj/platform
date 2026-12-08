using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// A group execution's log subscription, end to end, on the internal listener where the Portal's watcher reads it
/// (ADR009).
/// </summary>
/// <remarks>
/// Asserted against the running platform rather than against a schema, because every part of it that can go
/// wrong is a deployment concern rather than a composition one: whether the topic reaches Redis, whether the
/// endpoint will stream at all, and whether a subscriber is authorized the same way a query is. A schema
/// test proves the field exists; it proves nothing about any of those.
/// <para>
/// <b>Server-Sent Events, on an ordinary POST.</b> That is also what the Portal uses, and for the reason
/// stated on <c>ExecutionLogStream</c>: a request of its own, held for the length of an apply, through the same
/// authenticated pipeline as every other call. Asserting the transport the Portal actually uses is the
/// point â a WebSocket test would pass while the Portal saw nothing.
/// </para>
/// </remarks>
[TestClass]
public class ExecutionLogSubscriptionTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string InternalGraphQL = "/internal/graphql";

    private const string Subscription =
        """
        subscription OnExecutionLog($groupExecutionId: UUID!) {
          onExecutionLog(groupExecutionId: $groupExecutionId) {
            stepId
            sequence
            text
            isFinal
          }
        }
        """;

    private const string Append =
        """
        mutation Append($input: AppendExecutionLogInput!) {
          appendExecutionLog(input: $input) {
            accepted
            errors { __typename ... on Error { message } }
          }
        }
        """;

    // Why: this is the whole mechanism. A chunk published by the worker has to reach a subscriber that is
    // watching that group execution and nobody else's, and every step between the two â the topic name, Redis, the
    // streaming format â fails silently: the subscription stays open and simply never yields.
    [TestMethod]
    public async Task APublishedChunkReachesASubscriberWatchingThatGroupExecution()
    {
        // Given
        // As on a platform: the Execution Agent publishes the chunks (internal:execution:logs), and the Portal's
        // watcher reads them for every page showing the group.
        var watcher = await LembosApp.MachineTokenAsync(BuiltInServiceAccounts.PortalWatcher.ClientId, TestContext.CancellationToken);
        Assert.IsTrue(watcher.Issued, watcher.Body);
        var token = watcher.AccessToken!;
        var agent = await LembosApp.MachineTokenAsync(BuiltInServiceAccounts.ExecutionAgent.ClientId, TestContext.CancellationToken);
        Assert.IsTrue(agent.Issued, agent.Body);
        var watched = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.CancellationToken);

        cancellation.CancelAfter(TimeSpan.FromSeconds(30));

        var chunks = new List<JsonElement>();
        var subscribed = new TaskCompletionSource();

        var reader = Task.Run(
            async () =>
            {
                await foreach (var chunk in ReadAsync(token, watched, subscribed, cancellation.Token))
                {
                    chunks.Add(chunk);

                    if (chunk.GetProperty("isFinal").GetBoolean())
                        return;
                }
            },
            cancellation.Token);

        // The stream is open before anything is published. A topic holds nothing for a late subscriber, so
        // publishing first would race and the test would fail as "never yielded".
        await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellation.Token);

        // When
        //
        // The one on another group execution is what proves the topic is per group execution rather than a filter: a
        // subscriber who received it would be receiving somebody else's infrastructure plan.
        // A step id rather than a phase name: a chunk names the step it belongs to, which is the identity
        // of the thing being written to rather than a name that happened to be unique.
        var step = Guid.CreateVersion7();

        await PublishAsync(
            agent.AccessToken!, other, Guid.CreateVersion7(), 1, "somebody else's plan", false, cancellation.Token);
        await PublishAsync(agent.AccessToken!, watched, step, 1, "Terraform will perform", false, cancellation.Token);
        await PublishAsync(agent.AccessToken!, watched, step, 2, "Plan: 3 to add", true, cancellation.Token);

        await reader;

        // Then
        Assert.HasCount(2, chunks, "The subscriber did not receive both of its own group execution's chunks.");

        Assert.AreEqual("Terraform will perform", chunks[0].GetProperty("text").GetString());
        Assert.AreEqual(1, chunks[0].GetProperty("sequence").GetInt32());
        Assert.IsFalse(chunks[0].GetProperty("isFinal").GetBoolean());

        Assert.AreEqual("Plan: 3 to add", chunks[1].GetProperty("text").GetString());
        Assert.IsTrue(chunks[1].GetProperty("isFinal").GetBoolean());
    }

    // Why: a subscription is the one root field that keeps yielding after the request that opened it is
    // over, so an ungated one is not a leak of a single answer but a tap that stays open.
    [TestMethod]
    public async Task AnUnauthenticatedSubscriberIsRefused()
    {
        // Given
        using var request = Subscribe(Guid.CreateVersion7());

        // When
        var response = await LembosApp.OrchestratorInternalListenerClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, TestContext.CancellationToken);

        // Then
        Assert.IsFalse(
            response.IsSuccessStatusCode,
            "An anonymous caller opened a subscription on a running provisioning.");
    }

    /// <summary>Reads the event stream, signalling once the response has been accepted.</summary>
    private static async IAsyncEnumerable<JsonElement> ReadAsync(
        string accessToken,
        Guid groupExecutionId,
        TaskCompletionSource subscribed,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var request = Subscribe(groupExecutionId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await LembosApp.OrchestratorInternalListenerClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);

        Assert.IsTrue(
            response.IsSuccessStatusCode,
            $"The subscription was refused: {response.StatusCode}.");

        Assert.AreEqual(
            "text/event-stream",
            response.Content.Headers.ContentType?.MediaType,
            "The endpoint answered a subscription with a single document rather than a stream.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        subscribed.TrySetResult();

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);

            if (line is null)
                yield break;

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var payload = line["data:".Length..].Trim();

            if (payload.Length == 0)
                continue;

            using var document = JsonDocument.Parse(payload);

            Assert.IsFalse(
                document.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Array
                && errors.GetArrayLength() > 0,
                $"The subscription reported: {errors}");

            if (document.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("onExecutionLog", out var chunk))
            {
                yield return chunk.Clone();
            }
        }
    }

    private static HttpRequestMessage Subscribe(Guid groupExecutionId)
    {
        // The internal schema's: subscriptions are the platform's own (ADR009).
        var request = new HttpRequestMessage(HttpMethod.Post, InternalGraphQL)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    query = Subscription,
                    variables = new { groupExecutionId }
                }),
                Encoding.UTF8,
                "application/json")
        };

        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        return request;
    }

    private static async Task PublishAsync(
        string accessToken,
        Guid groupExecutionId,
        Guid stepId,
        int sequence,
        string text,
        bool isFinal,
        CancellationToken ct)
    {
        var result = await PlatformCalls.InternalGraphQlAsync(
            accessToken,
            Append,
            new
            {
                input = new { id = groupExecutionId, stepId, sequence, text, isFinal }
            },
            ct);

        PlatformCalls.AssertMade(result);
    }
}
