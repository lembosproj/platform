using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows.Releases;

/// <summary>
/// A release is made from a component's build (<c>createComponentRelease</c>) or by publishing a resource's spec
/// version, and then walks its path on its own (ADR015). Approving and retrying a destination are workflow mutations.
/// </summary>
/// <remarks>Every mutation's payload holds the release, re-read after the command.</remarks>
[MutationType]
public static partial class ReleaseMutations
{
    [Operation<CreateComponentReleaseCommand>]
    public static Task<ReleasePayload> CreateComponentReleaseAsync(
        CreateComponentReleaseCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var created = await mediator.SendAsync<CreateComponentReleaseCommand, CreateComponentReleaseResult>(
                input, cancellationToken);

            return await mediator.SendAsync<GetReleaseByIdQuery, ReleaseModel?>(new GetReleaseByIdQuery(created.Id), cancellationToken);
        }, ReleasePayload.Of, ReleasePayload.Refused);

    [Operation<AbandonReleaseCommand>]
    public static Task<ReleasePayload> AbandonReleaseAsync(
        AbandonReleaseCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AbandonReleaseCommand, Guid>(input, cancellationToken);
            return await mediator.SendAsync<GetReleaseByIdQuery, ReleaseModel?>(new GetReleaseByIdQuery(input.Id), cancellationToken);
        }, ReleasePayload.Of, ReleasePayload.Refused);
}

public sealed record ReleasePayload(ReleaseModel? Release, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ReleasePayload Of(ReleaseModel? release) => new(release, []);

    internal static ReleasePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
