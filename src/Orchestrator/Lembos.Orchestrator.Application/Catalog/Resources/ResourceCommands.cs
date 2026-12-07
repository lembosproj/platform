using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.Resources;

internal static class ResourceHandlers
{
    internal const string EntityType = "Resource";
}

/// <param name="BlueprintId">
/// Required, and must be a Resource blueprint. The logical blueprint, never a version. Which version provisions the
/// resource is decided per environment, so pinning one here would claim that the resource is provisioned the same
/// way everywhere.
/// </param>
[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record CreateResourceCommand(
    string Name,
    Guid OwnerId,
    Guid BlueprintId,
    Guid SoftwareSystemId,
    IReadOnlyList<CatalogDependencyDto>? Dependencies = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateResourceCommand>;

internal sealed class CreateResourceCommandHandler(
    IResourceRepository repository,
    ISoftwareSystemRepository softwareSystems,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateResourceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateResourceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, null, ResourceHandlers.EntityType, cancellationToken);
        await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(
            softwareSystems, request.SoftwareSystemId, cancellationToken);

        var blueprintType = await CatalogHandlerSupport.ResolveBlueprintTypeAsync(
            blueprints, request.BlueprintId, cancellationToken);

        var resource = new Resource(
            name,
            request.OwnerId,
            request.BlueprintId,
            blueprintType,
            request.SoftwareSystemId,
            RequestMapping.ToDependencies(request.Dependencies),
            RequestMapping.ToMetadata(request.Description, request.Tags, request.Links),
            actorId);

        repository.Add(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record RenameResourceCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameResourceCommand>, IExpectsConcurrencyToken;

internal sealed class RenameResourceCommandHandler(
    IResourceRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameResourceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameResourceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, resource.Id, ResourceHandlers.EntityType, cancellationToken);

        resource.Rename(name, actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record UpdateResourceMetadataCommand(
    Guid Id,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateResourceMetadataCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateResourceMetadataCommandHandler(
    IResourceRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateResourceMetadataCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateResourceMetadataCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);

        resource.UpdateDescription(request.Description, actorId);
        resource.ReplaceTags(request.Tags ?? [], actorId);
        resource.ReplaceLinks(RequestMapping.ToLinks(request.Links), actorId);

        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record ChangeResourceOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeResourceOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeResourceOwnerCommandHandler(
    IResourceRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeResourceOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeResourceOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, resource.Name.ToString(), cancellationToken);

        resource.ChangeOwner(request.OwnerId, actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record ChangeResourceBlueprintCommand(Guid Id, Guid BlueprintId)
    : ICommand<ChangeResourceBlueprintCommand>;

internal sealed class ChangeResourceBlueprintCommandHandler(
    IResourceRepository repository,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeResourceBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeResourceBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);
        var blueprintType = await CatalogHandlerSupport.ResolveBlueprintTypeAsync(
            blueprints, request.BlueprintId, cancellationToken);

        resource.ChangeBlueprint(request.BlueprintId, blueprintType, actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record ChangeResourceSoftwareSystemCommand(Guid Id, Guid SoftwareSystemId)
    : ICommand<ChangeResourceSoftwareSystemCommand>;

internal sealed class ChangeResourceSoftwareSystemCommandHandler(
    IResourceRepository repository,
    ISoftwareSystemRepository softwareSystems,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeResourceSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeResourceSoftwareSystemCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);
        await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(
            softwareSystems, request.SoftwareSystemId, cancellationToken);

        resource.ChangeSoftwareSystem(request.SoftwareSystemId, actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record ReplaceResourceDependenciesCommand(
    Guid Id,
    IReadOnlyList<CatalogDependencyDto> Dependencies)
    : ICommand<ReplaceResourceDependenciesCommand>;

internal sealed class ReplaceResourceDependenciesCommandHandler(
    IResourceRepository repository,
    IInstanceSpecRepository specs,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ReplaceResourceDependenciesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ReplaceResourceDependenciesCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);

        var dependencies = RequestMapping.ToDependencies(request.Dependencies);

        // Before the aggregate is touched, as an archive's guard is: a refusal must find nothing changed.
        await CatalogDependencyGuard.EnsureNoReadDependencyRemovedAsync(
            specs, EntityRef.To(CatalogEntityTypes.Resource, resource.Id), resource.Dependencies, dependencies, cancellationToken);

        resource.ReplaceDependencies(dependencies, actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesArchive)]
public sealed record ArchiveResourceCommand(Guid Id) : ICommand<ArchiveResourceCommand>;

internal sealed class ArchiveResourceCommandHandler(
    IResourceRepository repository,
    IInstanceSpecRepository specs,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveResourceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveResourceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);

        // Before the aggregate is touched, because a refusal that arrives after the entity has been
        // mutated relies on nothing having saved yet — true here, and a fragile thing to rely on.
        await CatalogArchiveGuard.EnsureNoLiveSpecReferencesAsync(
            specs,
            EntityRef.To(CatalogEntityTypes.Resource, resource.Id),
            $"'{resource.Name}'",
            cancellationToken);

        resource.Archive(actorId);
        repository.Update(resource);
        return resource.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogResourcesArchive)]
public sealed record RestoreResourceCommand(Guid Id) : ICommand<RestoreResourceCommand>;

internal sealed class RestoreResourceCommandHandler(
    IResourceRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreResourceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreResourceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var resource = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ResourceHandlers.EntityType, cancellationToken);

        resource.Restore(actorId);
        repository.Update(resource);
        return resource.Id;
    }
}
