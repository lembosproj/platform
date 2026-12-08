using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

/// <summary>Previews: asking what a draft would change, without changing anything (ADR012).</summary>
[MutationType]
public static partial class DraftVersionPreviewMutations
{
    [Operation<PreviewDraftVersionCommand>]
    public static Task<WorkflowPayload> PreviewDraftVersionAsync(
        PreviewDraftVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<PreviewDraftVersionCommand, Guid>(input, cancellationToken);

            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    [Operation<CancelDraftVersionPreviewCommand>]
    public static Task<IdPayload> CancelDraftVersionPreviewAsync(
        CancelDraftVersionPreviewCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<CancelDraftVersionPreviewCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);
}

public sealed record WorkflowPayload(WorkflowDto? Workflow, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static WorkflowPayload Of(WorkflowDto? workflow) => new(workflow, []);

    internal static WorkflowPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
