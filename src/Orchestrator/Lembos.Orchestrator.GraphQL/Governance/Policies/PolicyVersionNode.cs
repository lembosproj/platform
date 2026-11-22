using DispatchR;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

[ObjectType<PolicyVersionDto>]
public static partial class PolicyVersionNode
{
    /// <remarks>
    /// Per version, not batched, because a page reads it only for the draft it shows, and a version that is not a draft
    /// asks nothing.
    /// </remarks>
    [Operation<GetPolicyVersionReadinessQuery>]
    public static async Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] PolicyVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? null
            : await mediator.SendAsync<GetPolicyVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>(
                new GetPolicyVersionReadinessQuery(version.PolicyId, version.Id), cancellationToken);
}
