using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>A step's finished transcript, as a reader is told about it without reading it.</summary>
/// <param name="Bytes">Its length in UTF-8 bytes. A reader asks for ranges of these bytes.</param>
/// <param name="Digest"><c>sha256:</c> and the hex of the text's SHA-256.</param>
/// <param name="RemovedAt">When retention removed it. Null while it is kept.</param>
/// <param name="RemovalPolicy">The policy that removed it, as it was worded then: <c>Kept for 90 days</c>.</param>
/// <param name="Head">Its first lines, kept on the step once the rest was removed.</param>
/// <param name="Tail">Its last lines, kept on the step once the rest was removed.</param>
/// <param name="OmittedLines">How many lines were removed between the two. Zero while it is kept.</param>
public sealed record StepTranscriptDto(
    long Bytes,
    long Lines,
    string? Digest,
    DateTimeOffset? RemovedAt,
    string? RemovalPolicy,
    string? Head,
    string? Tail,
    long OmittedLines);

/// <summary>
/// A range of one step execution's transcript, read through the Orchestrator (ADR013).
/// </summary>
/// <remarks>
/// <b>By byte range, never by a link to the object.</b> A signed URL is a second gate, valid for whoever holds it for
/// as long as it lasts. Read here, the gates stay the workflow's own: <c>automation:workflows:read</c>, and for a check
/// or a reading its subject's read permission too, as <c>workflow</c> asks (ADR012).
/// <para>
/// A running step reads what has arrived so far, and says the last chunk it covers so a reader can take the rest
/// from the live stream. A step whose transcript retention removed reads nothing, but its totals still show how much
/// was there.
/// </para>
/// </remarks>
/// <param name="Offset">Where to start, in bytes. Null reads the last <paramref name="Length"/> bytes.</param>
/// <param name="Length">How many bytes, at most <see cref="MaxLength"/>.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetStepTranscriptQuery(Guid StepId, long? Offset = null, int Length = GetStepTranscriptQuery.DefaultLength)
    : IQuery<GetStepTranscriptQuery, TranscriptSlice?>
{
    /// <summary>What a reader opening a step reads: the end of it, where a failure explains itself.</summary>
    public const int DefaultLength = 128 * 1024;

    /// <summary>The most one read returns, so a transcript of any size is read in bounded pieces.</summary>
    public const int MaxLength = 1024 * 1024;
}

internal sealed class GetStepTranscriptQueryHandler(
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    ActivitySubjectResolver subjects,
    ITranscriptStore transcripts)
    : IRequestHandler<GetStepTranscriptQuery, ValueTask<TranscriptSlice?>>
{
    public async ValueTask<TranscriptSlice?> Handle(
        GetStepTranscriptQuery request,
        CancellationToken cancellationToken)
    {
        if (await executions.FindByStepAsync(request.StepId, cancellationToken) is not { } execution
            || await workflows.GetAsync(execution.WorkflowId, cancellationToken) is not { } workflow
            || !subjects.MayRead(workflow))
        {
            return null;
        }

        var step = execution.Steps.Single(each => each.Id == request.StepId);

        // Gone, and the step says so. The excerpt it kept is on the step itself, not here.
        if (step.TranscriptRemovedAt is not null)
        {
            return TranscriptSlice.Empty(isComplete: true) with
            {
                TotalBytes = step.Transcript?.Bytes ?? 0,
                TotalLines = step.Transcript?.Lines ?? 0
            };
        }

        if (step.Transcript is not null)
        {
            return await transcripts.ReadAsync(
                request.StepId, step.Transcript, request.Offset, request.Length, cancellationToken);
        }

        // No seal: running, waiting to be tried again, or closed when the store would not take the sealed transcript.
        // Each reads the chunks as they arrived, and an ended step's are all there will be.
        var arrived = await transcripts.ReadAsync(request.StepId, null, request.Offset, request.Length, cancellationToken);

        return step.Status is StepStatus.Running or StepStatus.Pending
            ? arrived
            : arrived with { IsComplete = true, Through = null };
    }
}
