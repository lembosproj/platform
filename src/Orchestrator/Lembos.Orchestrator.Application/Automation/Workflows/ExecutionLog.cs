using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// One piece of a running step's transcript, as it is produced.
/// </summary>
/// <remarks>
/// <b>Transport and record at once</b> (ADR013). It is published to whoever is watching the group execution, and
/// appended to the step's transcript in <see cref="ITranscriptStore"/>. When the step ends, the chunks it kept are its
/// transcript. So a reader who arrives late reads what they missed from the store, and the rest from the stream.
/// </remarks>
/// <param name="GroupExecutionId">The group execution being watched.</param>
/// <param name="StepId">
/// The step execution this output belongs to: the step rather than the phase, so the join is exact (ADR013).
/// </param>
/// <param name="Attempt">
/// Which attempt at the step printed it. A step that its worker left part way through is tried again, and the new
/// attempt counts its chunks from one. This number keeps the attempts apart. The attempt is the group execution's
/// interruptions plus one. It is never the worker's retry count, which starts again at one each time
/// Temporal delivers the activity again.
/// </param>
/// <param name="Sequence">
/// Where this sits in its attempt, counted by whatever is running it. Chunks arrive over one topic and the
/// transport does not promise ordering, so a reader that appends them as they arrive can put two of them in the wrong
/// order.
/// <para>
/// <b>Per step, and not per group.</b> Each step is relayed by its own sender counting from one, so these numbers are
/// only comparable within a step. Anything ordering a whole group's chunks by this will interleave them.
/// </para>
/// </param>
/// <param name="IsFinal">
/// Whether the phase has ended. It tells a reader that silence means finished rather than slow, which a spinner
/// cannot tell on its own.
/// </param>
public sealed record ExecutionLogChunk(
    Guid GroupExecutionId,
    Guid StepId,
    int Attempt,
    int Sequence,
    string Text,
    bool IsFinal,
    DateTimeOffset At);

/// <summary>
/// Where a chunk goes once it has been accepted.
/// </summary>
/// <remarks>
/// An abstraction, because the transport belongs to the schema layer and this layer may not reference it. Every other
/// outbound edge here is separated the same way.
/// </remarks>
public interface IExecutionLogChannel
{
    Task PublishAsync(ExecutionLogChunk chunk, CancellationToken ct = default);
}

/// <summary>
/// Drops what it is given, which is what a host with no subscription transport should do.
/// </summary>
/// <remarks>
/// This layer registers it, so the layer composes on its own. A host that has a transport replaces it. If it were left
/// unregistered, an executor's calls would fail in every host that does not compose the schema, over output that
/// nobody in that host could have been watching.
/// </remarks>
internal sealed class DiscardedExecutionLogChannel : IExecutionLogChannel
{
    public Task PublishAsync(ExecutionLogChunk chunk, CancellationToken ct = default) =>
        Task.CompletedTask;
}

/// <summary>
/// Carries one chunk of a running transcript to whoever is watching the group execution, and keeps it in the step's
/// transcript.
/// </summary>
/// <remarks>
/// Its permission is held by the execution agent, the only principal that produces chunks. It returns whether the
/// chunk was accepted, not an id. Re-reading the group for each chunk would put a query behind every few lines of
/// output, only to answer with a record that has not changed.
/// <para>
/// Idempotent by its attempt and sequence: a chunk sent twice is kept once (see <see cref="ITranscriptStore"/>).
/// </para>
/// </remarks>
/// <param name="Id">The group execution the output came from.</param>
/// <param name="StepId">Which of its steps produced it — see <see cref="ExecutionLogChunk.StepId"/>.</param>
/// <param name="Attempt">
/// See <see cref="ExecutionLogChunk.Attempt"/>. One for a sender that does not count them.
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.Logs)]
public sealed record AppendExecutionLogCommand(
    Guid Id,
    Guid StepId,
    int Sequence,
    string Text,
    bool IsFinal = false,
    int Attempt = 1) : ICommand<AppendExecutionLogCommand, bool>;

internal sealed class AppendExecutionLogCommandHandler(
    IExecutionLogChannel channel,
    IGroupExecutionReader executions,
    ITranscriptStore transcripts)
    : IRequestHandler<AppendExecutionLogCommand, ValueTask<bool>>
{
    public async ValueTask<bool> Handle(
        AppendExecutionLogCommand request,
        CancellationToken cancellationToken)
    {
        var chunk = new ExecutionLogChunk(
            request.Id,
            request.StepId,
            request.Attempt,
            request.Sequence,
            request.Text,
            request.IsFinal,
            DateTimeOffset.UtcNow);

        // Published whatever the store makes of it. The live view is worth keeping when the database is slow, and a
        // topic nobody subscribes to discards what is published to it.
        await channel.PublishAsync(chunk, cancellationToken);

        // The chunk is also stored, because the stored chunks are the transcript (ADR013). Only for a step of this group
        // execution that is still running: an ended step was sealed without it, and live viewers have already seen it.
        if (request.Text.Length > 0 && await TakesOutputAsync(request, cancellationToken))
        {
            await transcripts.AppendAsync(
                new TranscriptChunk(request.Id, request.StepId, request.Attempt, request.Sequence, request.Text),
                cancellationToken);
        }

        return true;
    }

    private async ValueTask<bool> TakesOutputAsync(AppendExecutionLogCommand request, CancellationToken ct) =>
        await executions.FindByStepAsync(request.StepId, ct) is { } execution
               && execution.Id == request.Id
               && execution.Steps.Single(each => each.Id == request.StepId).Status == StepStatus.Running;
}
