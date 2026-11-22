using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows.Releases;

/// <summary>
/// A release is made from a component's build (<c>createComponentRelease</c>) or by publishing a resource's spec
/// version, and then walks its path on its own (ADR015). Approving and retrying a destination are workflow mutations.
/// </summary>
/// <remarks>Every mutation returns the release, re-read after the command.</remarks>
[MutationType]
public static partial class ReleaseMutations
{
    [Operation<CreateComponentReleaseCommand>]
    public static async Task<ReleaseModel?> CreateComponentReleaseAsync(
        CreateComponentReleaseCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var created = await mediator.SendAsync<CreateComponentReleaseCommand, CreateComponentReleaseResult>(
            input, cancellationToken);

        return await mediator.SendAsync<GetReleaseByIdQuery, ReleaseModel?>(new GetReleaseByIdQuery(created.Id), cancellationToken);
    }

    [Operation<AbandonReleaseCommand>]
    public static async Task<ReleaseModel?> AbandonReleaseAsync(
        AbandonReleaseCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AbandonReleaseCommand, Guid>(input, cancellationToken);
        return await mediator.SendAsync<GetReleaseByIdQuery, ReleaseModel?>(new GetReleaseByIdQuery(input.Id), cancellationToken);
    }
}
