using System.Runtime.CompilerServices;
using DispatchR;
using HotChocolate.Subscriptions;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

/// <summary>
/// Streams a group execution's tool output as it is produced. Changes to the group itself go through
/// <c>EntityActivitySubscriptions</c>.
/// </summary>
/// <remarks>
/// It carries no history. Earlier output is read through <c>stepTranscript</c> (ADR013).
/// </remarks>
[ExtendObjectType(OperationTypeNames.Subscription)]
public static partial class ExecutionSubscriptions
{
    /// <remarks>
    /// One topic per group execution, so output the viewer is not watching never reaches them.
    /// </remarks>
    [Subscribe(With = nameof(SubscribeToExecutionLogAsync))]
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static ExecutionLogChunk OnExecutionLog(
        Guid groupExecutionId,
        [EventMessage] ExecutionLogChunk chunk) => chunk;

    /// <summary>The topic, ended when the host is shutting down.</summary>
    /// <remarks>
    /// Written out rather than left to <c>[Topic]</c> because of shutdown. The topic never completes, and ASP.NET's
    /// graceful shutdown waits for in-flight requests, so one open subscription would hold the host until its timeout.
    /// The stopping token ends the stream, and the client reconnects to the next instance.
    /// </remarks>
    public static async IAsyncEnumerable<ExecutionLogChunk> SubscribeToExecutionLogAsync(
        Guid groupExecutionId,
        ITopicEventReceiver receiver,
        IHostApplicationLifetime lifetime,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.ApplicationStopping);

        var stream = await receiver.SubscribeAsync<ExecutionLogChunk>(
            TopicExecutionLogChannel.TopicFor(groupExecutionId), linked.Token);

        await foreach (var chunk in stream.ReadEventsAsync().WithCancellation(linked.Token))
            yield return chunk;
    }
}

/// <summary>The write side of the same channel.</summary>
[MutationType]
public static partial class ExecutionLogMutations
{
    /// <remarks>
    /// Returns whether the chunk was accepted, not the group, so a chunk costs no re-read of the aggregate. The chunk
    /// is also kept in the step's transcript (see <see cref="ExecutionLogChunk"/>).
    /// </remarks>
    [Operation<AppendExecutionLogCommand>]
    public static Task<AppendExecutionLogPayload> AppendExecutionLogAsync(
        AppendExecutionLogCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<AppendExecutionLogCommand, bool>(input, cancellationToken),
            AppendExecutionLogPayload.Of,
            AppendExecutionLogPayload.Refused);
}

/// <summary>Publishes a chunk onto the topic the subscription reads.</summary>
/// <remarks>
/// It lives here, not beside the Application contract, because the Application layer may not reference Hot Chocolate.
/// </remarks>
public sealed class TopicExecutionLogChannel(ITopicEventSender sender) : IExecutionLogChannel
{
    public Task PublishAsync(ExecutionLogChunk chunk, CancellationToken ct = default) =>
        sender.SendAsync(TopicFor(chunk.GroupExecutionId), chunk, ct).AsTask();

    /// <summary>The topic name. The publisher and the subscriber both build it here.</summary>
    public static string TopicFor(Guid groupExecutionId) => $"execution-log-{groupExecutionId}";
}

public sealed record AppendExecutionLogPayload(bool? Accepted, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static AppendExecutionLogPayload Of(bool accepted) => new(accepted, []);

    internal static AppendExecutionLogPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
