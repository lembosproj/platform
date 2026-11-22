using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

/// <summary>Previews: asking what a draft would change, without changing anything (ADR012).</summary>
[MutationType]
public static partial class DraftVersionPreviewMutations
{
    [Operation<PreviewDraftVersionCommand>]
    public static async Task<WorkflowDto?> PreviewDraftVersionAsync(
        PreviewDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<PreviewDraftVersionCommand, Guid>(input, cancellationToken);

        return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
    }

    [Operation<CancelDraftVersionPreviewCommand>]
    public static async Task<Guid> CancelDraftVersionPreviewAsync(
        CancelDraftVersionPreviewCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CancelDraftVersionPreviewCommand, Guid>(input, cancellationToken);
}
