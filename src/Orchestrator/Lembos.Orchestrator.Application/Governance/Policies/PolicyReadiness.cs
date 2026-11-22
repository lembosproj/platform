using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

namespace Lembos.Orchestrator.Application.Governance.Policies;

/// <summary>
/// The status of each section of a draft policy version, and so whether the version can be published. This is the
/// aggregate's own reading, the same one that publishing checks before it refuses (ADR017). Null for a version that is
/// not a draft.
/// </summary>
/// <remarks>
/// This handler adds nothing to the reading. A policy's rules need no other aggregate and no parser, so the policy's
/// own reading is complete.
/// </remarks>
[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record GetPolicyVersionReadinessQuery(Guid Id, Guid VersionId)
    : IQuery<GetPolicyVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>;

internal sealed class GetPolicyVersionReadinessQueryHandler(IPolicyReader policies)
    : IRequestHandler<GetPolicyVersionReadinessQuery, ValueTask<IReadOnlyList<ReadinessSectionDto>?>>
{
    public async ValueTask<IReadOnlyList<ReadinessSectionDto>?> Handle(
        GetPolicyVersionReadinessQuery request,
        CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(request.Id, cancellationToken)
                     ?? throw new NotFoundException(PolicyHandlers.EntityType, request.Id);
        var version = policy.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Policy Version", request.VersionId);

        return version.Status == VersionStatus.Draft
            ? ReadinessSectionDto.From(policy.ReadinessOf(version))
            : null;
    }
}
