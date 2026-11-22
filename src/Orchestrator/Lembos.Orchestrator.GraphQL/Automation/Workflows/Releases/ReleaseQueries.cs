using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows.Releases;

[QueryType]
public static partial class ReleaseQueries
{
    [Operation<ListReleasesContainingArtifactQuery>]
    public static async Task<IReadOnlyList<ReleaseModel>> GetReleasesContainingArtifactAsync(
        Guid artifactId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListReleasesContainingArtifactQuery, IReadOnlyList<ReleaseModel>>(
            new ListReleasesContainingArtifactQuery(artifactId), cancellationToken);

    [Operation<GetReleaseByIdQuery>]
    public static async Task<ReleaseModel?> GetReleaseAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetReleaseByIdQuery, ReleaseModel?>(
            new GetReleaseByIdQuery(id), cancellationToken);

    /// <summary>One release by its qualified name, <c>namespace/name</c>.</summary>
    [Operation<GetReleaseByNameQuery>]
    public static async Task<ReleaseModel?> GetReleaseByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetReleaseByNameQuery, ReleaseModel?>(
            new GetReleaseByNameQuery(name), cancellationToken);
}
