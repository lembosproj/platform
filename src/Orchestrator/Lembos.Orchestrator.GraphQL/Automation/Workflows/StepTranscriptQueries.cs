using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

[QueryType]
public static partial class StepTranscriptQueries
{
    /// <summary>
    /// A range of one step's transcript, and the length of the whole (ADR013). Null where there is no such step.
    /// </summary>
    /// <param name="offset">
    /// Where to start, in bytes. When it is omitted, the read is the last <paramref name="length"/> bytes.
    /// </param>
    /// <param name="length">How many bytes, at most a mebibyte.</param>
    [Operation<GetStepTranscriptQuery>]
    public static async Task<TranscriptSlice?> GetStepTranscriptAsync(
        Guid stepId,
        IMediator mediator,
        CancellationToken cancellationToken,
        long? offset = null,
        int length = GetStepTranscriptQuery.DefaultLength) =>
        await mediator.SendAsync<GetStepTranscriptQuery, TranscriptSlice?>(
            new GetStepTranscriptQuery(stepId, offset, length), cancellationToken);
}
