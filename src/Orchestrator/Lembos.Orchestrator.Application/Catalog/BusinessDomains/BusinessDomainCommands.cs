using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Catalog.BusinessDomains;

/// <summary>
/// Shared loading and guarding for the BusinessDomain handlers.
/// </summary>
/// <remarks>
/// Ownership is checked against the entity that is already loaded, so reach costs no extra read. The qualified name is
/// passed to the guard because a reader can act on a refusal that names <c>payments/checkout</c>, but not on one that
/// names a GUID.
/// </remarks>
internal static class BusinessDomainGuards
{
    internal const string EntityType = "BusinessDomain";

    internal static async ValueTask<BusinessDomain> LoadReachableAsync(
        IBusinessDomainRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct)
    {
        var domain = await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
        await ownership.EnsureReachesAsync(domain.OwnerId, domain.Name.ToString(), ct);
        return domain;
    }

    internal static async ValueTask EnsureNameIsFreeAsync(
        IBusinessDomainRepository repository,
        Domain.SeedWork.QualifiedName name,
        Guid? exceptId,
        CancellationToken ct)
    {
        var existing = await repository.GetByQualifiedNameAsync(name, ct);
        if (existing is not null && existing.Id != exceptId)
            throw new OrchestratorDomainException($"A business domain named '{name}' already exists.");
    }
}

/// <param name="Name">Qualified name, <c>namespace/name</c>. A bare name goes into the default namespace.</param>
/// <param name="Type">A <c>BusinessDomainType</c> value: <c>BusinessArea</c> or <c>Capability</c>.</param>
/// <param name="ParentBusinessDomainId">
/// Optional parent. The parent must be strictly broader than <paramref name="Type"/>. The handler resolves the
/// parent's own type to check this, because the aggregate cannot see it.
/// </param>
[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record CreateBusinessDomainCommand(
    string Name,
    Guid OwnerId,
    string Type,
    Guid? ParentBusinessDomainId = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateBusinessDomainCommand>;

internal sealed class CreateBusinessDomainCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateBusinessDomainCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateBusinessDomainCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);
        var type = RequestMapping.ToEnum<BusinessDomainType>(request.Type, "business domain type");

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await BusinessDomainGuards.EnsureNameIsFreeAsync(repository, name, null, cancellationToken);

        // The ladder rule compares this domain's type against its parent's, and the aggregate cannot
        // see its parent — so the parent is resolved here and its type passed in.
        BusinessDomainType? parentType = null;
        if (request.ParentBusinessDomainId is { } parentId)
        {
            var parent = await repository.GetAsync(parentId, cancellationToken)
                ?? throw new NotFoundException(BusinessDomainGuards.EntityType, parentId);
            parentType = parent.Type;
        }

        var domain = new BusinessDomain(
            name,
            request.OwnerId,
            type,
            request.ParentBusinessDomainId,
            parentType,
            RequestMapping.ToMetadata(request.Description, request.Tags, request.Links),
            actorId);

        repository.Add(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record RenameBusinessDomainCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameBusinessDomainCommand>, IExpectsConcurrencyToken;

internal sealed class RenameBusinessDomainCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameBusinessDomainCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameBusinessDomainCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await BusinessDomainGuards.EnsureNameIsFreeAsync(repository, name, domain.Id, cancellationToken);

        domain.Rename(name, actorId);
        repository.Update(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record UpdateBusinessDomainMetadataCommand(
    Guid Id,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateBusinessDomainMetadataCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateBusinessDomainMetadataCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateBusinessDomainMetadataCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateBusinessDomainMetadataCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);

        // Three separate domain calls, each raising its own event only when that facet actually
        // changed — one coarse "updated" event would record that something changed but not what.
        domain.UpdateDescription(request.Description, actorId);
        domain.ReplaceTags(request.Tags ?? [], actorId);
        domain.ReplaceLinks(RequestMapping.ToLinks(request.Links), actorId);

        repository.Update(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record ChangeBusinessDomainOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeBusinessDomainOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeBusinessDomainOwnerCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeBusinessDomainOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeBusinessDomainOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        // Reach is required over both ends: over the current owner to give the entity away, and over
        // the new one so ownership cannot be pushed somewhere the caller has no authority.
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, domain.Name.ToString(), cancellationToken);

        domain.ChangeOwner(request.OwnerId, actorId);
        repository.Update(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record ChangeBusinessDomainTypeCommand(Guid Id, string Type)
    : ICommand<ChangeBusinessDomainTypeCommand>;

internal sealed class ChangeBusinessDomainTypeCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeBusinessDomainTypeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeBusinessDomainTypeCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);
        var type = RequestMapping.ToEnum<BusinessDomainType>(request.Type, "business domain type");

        var parentType = await ResolveParentTypeAsync(repository, domain, cancellationToken);
        // Demoting a populated area to a leaf breaks the invariant at the children, which the
        // aggregate cannot see — so whether any exist is resolved here and passed in.
        var hasChildDomains = await repository.HasChildDomainsAsync(domain.Id, cancellationToken);

        domain.ChangeType(type, parentType, hasChildDomains, actorId);
        repository.Update(domain);
        return domain.Id;
    }

    internal static async ValueTask<BusinessDomainType?> ResolveParentTypeAsync(
        IBusinessDomainRepository repository,
        BusinessDomain domain,
        CancellationToken ct)
    {
        if (domain.ParentBusinessDomainId is not { } parentId)
            return null;

        var parent = await repository.GetAsync(parentId, ct)
            ?? throw new NotFoundException(BusinessDomainGuards.EntityType, parentId);
        return parent.Type;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record ChangeBusinessDomainParentCommand(Guid Id, Guid? ParentBusinessDomainId)
    : ICommand<ChangeBusinessDomainParentCommand>;

internal sealed class ChangeBusinessDomainParentCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeBusinessDomainParentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeBusinessDomainParentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);

        BusinessDomainType? parentType = null;
        IReadOnlyList<Guid> ancestorIds = [];

        if (request.ParentBusinessDomainId is { } parentId)
        {
            var parent = await repository.GetAsync(parentId, cancellationToken)
                ?? throw new NotFoundException(BusinessDomainGuards.EntityType, parentId);
            parentType = parent.Type;
            // The chain is what makes the cycle check possible: a cyclic domain tree would make any
            // traversal — rendering the catalog, resolving inherited ownership — fail to terminate.
            ancestorIds = await repository.GetAncestorIdsAsync(parentId, cancellationToken);
        }

        domain.ChangeParent(request.ParentBusinessDomainId, parentType, ancestorIds, actorId);
        repository.Update(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsArchive)]
public sealed record ArchiveBusinessDomainCommand(Guid Id)
    : ICommand<ArchiveBusinessDomainCommand>;

internal sealed class ArchiveBusinessDomainCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveBusinessDomainCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveBusinessDomainCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);

        domain.Archive(actorId);
        repository.Update(domain);
        return domain.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogDomainsArchive)]
public sealed record RestoreBusinessDomainCommand(Guid Id)
    : ICommand<RestoreBusinessDomainCommand>;

internal sealed class RestoreBusinessDomainCommandHandler(
    IBusinessDomainRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreBusinessDomainCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreBusinessDomainCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var domain = await BusinessDomainGuards.LoadReachableAsync(repository, ownership, request.Id, cancellationToken);

        domain.Restore(actorId);
        repository.Update(domain);
        return domain.Id;
    }
}
