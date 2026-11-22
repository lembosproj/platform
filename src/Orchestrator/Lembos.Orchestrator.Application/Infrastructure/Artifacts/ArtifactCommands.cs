using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Artifacts;

internal static class ArtifactHandlers
{
    internal const string EntityType = "Artifact";

    internal static string Describe(Artifact artifact) => artifact.Coordinate;

    internal static ValueTask<Artifact> LoadAsync(
        IArtifactRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType, Describe, ct);

    internal static ArtifactProvenance ToProvenance(ArtifactProvenanceDto provenance) =>
        new(provenance.SourceRepository, provenance.SourceCommit, provenance.SourceRef,
            provenance.BuildRef, provenance.SignatureRef, provenance.SbomRef);
}

/// <summary>
/// Registers a built artifact: an OCI artifact in a registry. Its identity is the content <paramref name="Digest"/>,
/// not the tag. A tag can be moved, and "promote the same artifact" has to mean the same bytes.
/// </summary>
/// <remarks>
/// A pipeline sends it after every push, so it is idempotent. The same digest for the same component returns the
/// artifact that is already registered, so a retried or re-run job is not a failed build.
/// </remarks>
/// <param name="OwnerId">
/// The owning group. When omitted, it is the component's owner, which is what a pipeline means: a pipeline knows the
/// component it built, not the platform's group ids.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureArtifactsWrite)]
public sealed record PublishArtifactCommand(
    Guid ComponentId,
    string Repository,
    string Digest,
    ArtifactProvenanceDto Provenance,
    Guid? OwnerId = null,
    string? Tag = null) : ICommand<PublishArtifactCommand>;

internal sealed class PublishArtifactCommandHandler(
    IArtifactRepository repository,
    IComponentRepository components,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishArtifactCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PublishArtifactCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var component = await components.GetAsync(request.ComponentId, cancellationToken)
            ?? throw new NotFoundException("Component", request.ComponentId);

        var ownerId = request.OwnerId ?? component.OwnerId;

        await ownership.EnsureReachesAsync(ownerId, $"{request.Repository}@{request.Digest}", cancellationToken);

        // Identity is the digest, so the same content never becomes a second artifact. For the same component
        // that is the pipeline saying it again, and the first registration stands, provenance included: the
        // bytes are the ones it described. For another component it is a claim on bytes already claimed.
        if (await repository.GetByDigestAsync(request.Repository, request.Digest, cancellationToken) is { } existing)
        {
            if (existing.ComponentRef.Id == request.ComponentId)
                return existing.Id;

            var holder = await components.GetAsync(existing.ComponentRef.Id, cancellationToken);
            throw new OrchestratorDomainException(
                $"Artifact '{existing.Coordinate}' is already registered to component "
                + $"'{holder?.Name.ToString() ?? existing.ComponentRef.Id.ToString()}'. An artifact belongs to one "
                + "component; push the build to a repository of this component's own.");
        }

        var artifact = new Artifact(
            EntityRef.To(CatalogEntityTypes.Component, request.ComponentId),
            request.Repository,
            request.Digest,
            request.Tag,
            ArtifactHandlers.ToProvenance(request.Provenance),
            ownerId,
            actorId);

        repository.Add(artifact);
        return artifact.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureArtifactsWrite)]
public sealed record RecordArtifactSignatureCommand(Guid Id, string SignatureRef)
    : ICommand<RecordArtifactSignatureCommand>;

internal sealed class RecordArtifactSignatureCommandHandler(
    IArtifactRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RecordArtifactSignatureCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordArtifactSignatureCommand request, CancellationToken cancellationToken)
    {
        var artifact = await ArtifactHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        artifact.RecordSignature(request.SignatureRef, principal.PrincipalId);
        repository.Update(artifact);
        return artifact.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureArtifactsWrite)]
public sealed record RecordArtifactSbomCommand(Guid Id, string SbomRef)
    : ICommand<RecordArtifactSbomCommand>;

internal sealed class RecordArtifactSbomCommandHandler(
    IArtifactRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RecordArtifactSbomCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordArtifactSbomCommand request, CancellationToken cancellationToken)
    {
        var artifact = await ArtifactHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        artifact.RecordSbom(request.SbomRef, principal.PrincipalId);
        repository.Update(artifact);
        return artifact.Id;
    }
}

/// <summary>
/// Blocks the artifact from deployment, for example after a disclosed CVE, a leaked secret or a bad build. Quarantine
/// deliberately skips the ownership reach check. Whoever holds the quarantine permission must be able to block a
/// disclosed CVE. Requiring reach over the owning group would stall a security response until someone in the right
/// team is available.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureArtifactsQuarantine)]
public sealed record QuarantineArtifactCommand(Guid Id, string Reason)
    : ICommand<QuarantineArtifactCommand>;

internal sealed class QuarantineArtifactCommandHandler(
    IArtifactRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<QuarantineArtifactCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(QuarantineArtifactCommand request, CancellationToken cancellationToken)
    {
        var artifact = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(ArtifactHandlers.EntityType, request.Id);

        artifact.Quarantine(request.Reason, principal.PrincipalId);
        repository.Update(artifact);
        return artifact.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureArtifactsQuarantine)]
public sealed record ReleaseArtifactFromQuarantineCommand(Guid Id)
    : ICommand<ReleaseArtifactFromQuarantineCommand>;

internal sealed class ReleaseArtifactFromQuarantineCommandHandler(
    IArtifactRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ReleaseArtifactFromQuarantineCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ReleaseArtifactFromQuarantineCommand request,
        CancellationToken cancellationToken)
    {
        var artifact = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(ArtifactHandlers.EntityType, request.Id);

        artifact.ReleaseFromQuarantine(principal.PrincipalId);
        repository.Update(artifact);
        return artifact.Id;
    }
}

/// <summary>
/// Marks the artifact as no longer retrievable, because the registry lost it or garbage-collected it. This is different
/// from quarantine. Nothing is wrong with the artifact. It is gone, and a deployment pinned to it can never succeed
/// again.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureArtifactsQuarantine)]
public sealed record MarkArtifactUnavailableCommand(Guid Id, string Reason)
    : ICommand<MarkArtifactUnavailableCommand>;

internal sealed class MarkArtifactUnavailableCommandHandler(
    IArtifactRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<MarkArtifactUnavailableCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(MarkArtifactUnavailableCommand request, CancellationToken cancellationToken)
    {
        var artifact = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(ArtifactHandlers.EntityType, request.Id);

        artifact.MarkUnavailable(request.Reason, principal.PrincipalId);
        repository.Update(artifact);
        return artifact.Id;
    }
}
