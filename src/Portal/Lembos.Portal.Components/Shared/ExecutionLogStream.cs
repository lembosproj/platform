using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Subscribes to a delivery run over the Orchestrator's internal GraphQL endpoint, as the Portal's watcher.
/// </summary>
/// <remarks>
/// <see cref="GraphQLEventStream"/> holds the transport and says why it is Server-Sent Events and not a WebSocket.
/// This class holds the document and the shape it parses. Pages read it through <see cref="ExecutionLogHub"/>, which
/// holds one of these per run for every page that shows it.
/// <para>
/// <b>Server-only, and marked so.</b> Like <see cref="SpecDocumentFetcher"/>, this holds an HTTP response open for as
/// long as a Terraform apply takes. The Portal renders interactively on the server, so nothing here runs in a browser.
/// </para>
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class ExecutionLogStream(
    IHttpClientFactory factory,
    ILogger<ExecutionLogStream> logger) : IExecutionLogStream
{
    /// <summary>The registered client's name, so the host configures the address and the token in one place.</summary>
    public const string ClientName = "run-logs";

    /// <summary>
    /// The subscription document, written here and not generated.
    /// </summary>
    /// <remarks>
    /// It does not come from the generated client, for the reason that <see cref="GraphQLEventStream"/> gives: the
    /// hub needs to know the moment the server accepts. So the compiler checks nothing here.
    /// <c>SubscriptionDocumentTests</c> checks it against the internal schema instead.
    /// </remarks>
    internal const string Document =
        """
        subscription OnExecutionLog($groupExecutionId: UUID!) {
          onExecutionLog(groupExecutionId: $groupExecutionId) {
            stepId
            attempt
            sequence
            text
            isFinal
          }
        }
        """;

    public IAsyncEnumerable<ExecutionLogChunk> WatchAsync(
        Guid runId,
        CancellationToken ct,
        Action? opened = null) =>
        GraphQLEventStream.ReadAsync(
            factory, ClientName, logger, Document, new { groupExecutionId = runId }, "onExecutionLog",
            chunk => new ExecutionLogChunk(
                chunk.GetProperty("stepId").GetGuid(),
                chunk.GetProperty("attempt").GetInt32(),
                chunk.GetProperty("sequence").GetInt32(),
                chunk.GetProperty("text").GetString() ?? string.Empty,
                chunk.GetProperty("isFinal").GetBoolean()),
            ct,
            opened);
}
