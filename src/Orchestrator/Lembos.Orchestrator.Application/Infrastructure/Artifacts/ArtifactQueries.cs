using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Infrastructure.Artifacts;

// ── Read models ──

/// <summary>
/// Where a build came from. Carried on every artifact because promotion claims and supply-chain
/// guardrails both need it: "the artifact verified in staging reached production" is only checkable if
/// the artifact records its own origin.
/// </summary>
public sealed record ArtifactProvenanceDto(
    string SourceRepository,
    string SourceCommit,
    string? SourceRef = null,
    string? BuildRef = null,
    string? SignatureRef = null,
    string? SbomRef = null)
{
    /// <summary>
    /// The commit's own page, where the source is on a host whose address for a commit is known: GitHub, GitLab or
    /// Bitbucket. Null elsewhere. There the commit is still shown, but not linked.
    /// </summary>
    public string? SourceCommitUrl => CommitPage(SourceRepository, SourceCommit);

    private static string? CommitPage(string repository, string commit)
    {
        if (!Uri.TryCreate(repository.Trim(), UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(commit))
        {
            return null;
        }

        var path = address.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^".git".Length];

        var root = $"{address.Scheme}://{address.Authority}{path}";
        var sha = Uri.EscapeDataString(commit.Trim());

        return address.Host.ToLowerInvariant() switch
        {
            "github.com" => $"{root}/commit/{sha}",
            "gitlab.com" => $"{root}/-/commit/{sha}",
            "bitbucket.org" => $"{root}/commits/{sha}",
            _ => null
        };
    }
}

public sealed record ArtifactModel(
    Guid Id,
    Guid ComponentId,
    string Repository,
    string Digest,
    string Coordinate,
    string? Tag,
    ArtifactStatus Status,
    string? QuarantineReason,
    bool IsDeployable,
    ArtifactProvenanceDto Provenance,
    bool IsSigned,
    bool HasSbom,
    Guid OwnerId,
    DateTimeOffset PublishedAt,
    AuditDto Audit);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IArtifactReadStore
{
    Task<ArtifactModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Looks up many ids at once. Rollouts and release items both name an artifact, and this keeps a page of either
    /// from resolving its artifacts one at a time.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ArtifactModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    Task<PagedResult<ArtifactModel>> ListAsync(ListArtifactsQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<ArtifactModel>> ListPageAsync(
        ListArtifactsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Deployable artifacts for a component, newest first. Quarantined and unavailable ones are excluded
    /// here rather than filtered by the caller, so no picker can offer something a deployment would refuse.
    /// </summary>
    Task<IReadOnlyList<ArtifactModel>> ListDeployableAsync(
        Guid componentId,
        int limit,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.InfrastructureArtifactsRead)]
public sealed record GetArtifactByIdQuery(Guid Id) : IQuery<GetArtifactByIdQuery, ArtifactModel?>;

internal sealed class GetArtifactByIdQueryHandler(IArtifactReadStore store)
    : IRequestHandler<GetArtifactByIdQuery, ValueTask<ArtifactModel?>>
{
    public async ValueTask<ArtifactModel?> Handle(
        GetArtifactByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.InfrastructureArtifactsRead)]
public sealed record ListArtifactsQuery(
    Guid? ComponentId = null,
    string? Status = null,
    string? Repository = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null,
    string? Search = null)
    : IQuery<ListArtifactsQuery, PagedResult<ArtifactModel>>;

internal sealed class ListArtifactsQueryHandler(IArtifactReadStore store)
    : IRequestHandler<ListArtifactsQuery, ValueTask<PagedResult<ArtifactModel>>>
{
    public async ValueTask<PagedResult<ArtifactModel>> Handle(
        ListArtifactsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListArtifactsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.InfrastructureArtifactsRead)]
public sealed record ListArtifactsPageQuery(ListArtifactsQuery Filter, PagingArguments Paging)
    : IQuery<ListArtifactsPageQuery, Page<ArtifactModel>>;

internal sealed class ListArtifactsPageQueryHandler(IArtifactReadStore store)
    : IRequestHandler<ListArtifactsPageQuery, ValueTask<Page<ArtifactModel>>>
{
    public async ValueTask<Page<ArtifactModel>> Handle(
        ListArtifactsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// Artifacts a component may actually deploy, newest first. Excludes quarantined and unavailable ones, so
/// a deployment picker cannot offer something that would be refused or cannot be fetched.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureArtifactsRead)]
public sealed record ListDeployableArtifactsQuery(Guid ComponentId, int Limit = 50)
    : IQuery<ListDeployableArtifactsQuery, IReadOnlyList<ArtifactModel>>;

internal sealed class ListDeployableArtifactsQueryHandler(IArtifactReadStore store)
    : IRequestHandler<ListDeployableArtifactsQuery, ValueTask<IReadOnlyList<ArtifactModel>>>
{
    public async ValueTask<IReadOnlyList<ArtifactModel>> Handle(
        ListDeployableArtifactsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListDeployableAsync(request.ComponentId, request.Limit, cancellationToken);
}
