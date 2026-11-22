using DispatchR;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

[ObjectType<ApiSpecVersionDto>]
public static partial class ApiSpecVersionNode
{
    /// <summary>
    /// The status of each section of a draft, and so whether it can be published. Publishing refuses on the same
    /// reading (ADR017). Null for a version that is not a draft.
    /// </summary>
    /// <remarks>
    /// Per version rather than batched: a page reads it only for the draft it shows.
    /// </remarks>
    [Operation<GetApiSpecVersionReadinessQuery>]
    public static async Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] ApiSpecVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? null
            : await mediator.SendAsync<GetApiSpecVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>(
                new GetApiSpecVersionReadinessQuery(version.Id), cancellationToken);
}
