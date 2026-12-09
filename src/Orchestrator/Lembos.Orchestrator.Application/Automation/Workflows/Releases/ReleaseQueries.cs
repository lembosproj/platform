using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

// ── Read models ──

/// <summary>One subject a release carries and the version it ships (ADR015).</summary>
/// <param name="SubjectType">The subject's type: <c>component</c> or <c>resource</c>.</param>
/// <param name="ArtifactId">The build a component ships; null for a resource.</param>
/// <param name="VersionId">The spec version the component or resource walks with.</param>
public sealed record ReleaseItemDto(Guid SubjectId, string SubjectType, Guid? ArtifactId, Guid VersionId);

/// <summary>
/// A release as a reader sees it: one release workflow along its subject's path, in the shape a release has (ADR015).
/// </summary>
/// <param name="ReadyAt">When it was made, which is when it started.</param>
/// <param name="ReleasedAt">When it first deployed in production; null until it has.</param>
/// <param name="RunCount">How many of its deploy groups have been reached.</param>
/// <param name="RunsStartedAt">When its first deploy group was reached; null before any was.</param>
/// <param name="RunsFinishedAt">
/// When its last deploy group ended; null while one is going, or before any was reached.
/// </param>
public sealed record ReleaseModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    ReleaseStatus Status,
    Guid OwnerId,
    Guid? SoftwareSystemId,
    string? Description,
    string? HighestStageReached,
    DateTimeOffset? ReadyAt,
    DateTimeOffset? ReleasedAt,
    IReadOnlyList<ReleaseItemDto> Items,
    AuditDto Audit,
    ReleaseProgress Progress = ReleaseProgress.Ready,
    string? SubjectType = null,
    string? WaitingAtNodeKey = null,
    string? WaitingReason = null,
    int RunCount = 0,
    DateTimeOffset? RunsStartedAt = null,
    DateTimeOffset? RunsFinishedAt = null);

[RequiresPermission(PermissionNames.DeliveryReleasesRead)]
public sealed record GetReleaseByIdQuery(Guid Id)
    : IQuery<GetReleaseByIdQuery, ReleaseModel?>;

internal sealed class GetReleaseByIdQueryHandler(ReleaseReader releaseReader)
    : IRequestHandler<GetReleaseByIdQuery, ValueTask<ReleaseModel?>>
{
    public async ValueTask<ReleaseModel?> Handle(
        GetReleaseByIdQuery request,
        CancellationToken cancellationToken) =>
        await releaseReader.FindAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryReleasesRead)]
public sealed record GetReleaseByNameQuery(string Name)
    : IQuery<GetReleaseByNameQuery, ReleaseModel?>;

internal sealed class GetReleaseByNameQueryHandler(ReleaseReader releaseReader)
    : IRequestHandler<GetReleaseByNameQuery, ValueTask<ReleaseModel?>>
{
    public async ValueTask<ReleaseModel?> Handle(
        GetReleaseByNameQuery request,
        CancellationToken cancellationToken) =>
        await releaseReader.FindByNameAsync(RequestMapping.ToQualifiedName(request.Name).ToString(), cancellationToken);
}

/// <summary>
/// Every release that shipped a given artifact. An incident needs this reverse lookup: a CVE is disclosed against an
/// image, and the question is which releases carried it and where they went.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryReleasesRead)]
public sealed record ListReleasesContainingArtifactQuery(Guid ArtifactId)
    : IQuery<ListReleasesContainingArtifactQuery, IReadOnlyList<ReleaseModel>>;

internal sealed class ListReleasesContainingArtifactQueryHandler(ReleaseReader releaseReader)
    : IRequestHandler<ListReleasesContainingArtifactQuery, ValueTask<IReadOnlyList<ReleaseModel>>>
{
    public async ValueTask<IReadOnlyList<ReleaseModel>> Handle(
        ListReleasesContainingArtifactQuery request,
        CancellationToken cancellationToken) =>
        await releaseReader.ListOfArtifactAsync(request.ArtifactId, cancellationToken);
}
