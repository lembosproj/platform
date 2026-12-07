using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.Components;

internal static class ComponentHandlers
{
    internal const string EntityType = "Component";
}

/// <param name="BlueprintId">
/// Required. The blueprint is the component's type (ADR004). The handler resolves the blueprint to confirm that it is
/// a Component blueprint before the aggregate accepts it.
/// </param>
/// <param name="Lifecycle">A <c>LifecycleStage</c> value: experimental, beta, production, deprecated, retired.</param>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record CreateComponentCommand(
    string Name,
    Guid OwnerId,
    Guid BlueprintId,
    string Lifecycle,
    Guid SoftwareSystemId,
    Guid? ParentComponentId = null,
    IReadOnlyList<CatalogDependencyDto>? Dependencies = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateComponentCommand>;

internal sealed class CreateComponentCommandHandler(
    IComponentRepository repository,
    ISoftwareSystemRepository softwareSystems,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateComponentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateComponentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, null, ComponentHandlers.EntityType, cancellationToken);
        await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(
            softwareSystems, request.SoftwareSystemId, cancellationToken);

        var blueprintType = await CatalogHandlerSupport.ResolveBlueprintTypeAsync(
            blueprints, request.BlueprintId, cancellationToken);

        if (request.ParentComponentId is { } parentId && await repository.GetAsync(parentId, cancellationToken) is null)
            throw new NotFoundException(ComponentHandlers.EntityType, parentId);

        var component = new Component(
            name,
            request.OwnerId,
            request.BlueprintId,
            blueprintType,
            RequestMapping.ToLifecycleStage(request.Lifecycle),
            request.ParentComponentId,
            request.SoftwareSystemId,
            RequestMapping.ToDependencies(request.Dependencies),
            RequestMapping.ToMetadata(request.Description, request.Tags, request.Links),
            actorId);

        repository.Add(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record RenameComponentCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameComponentCommand>, IExpectsConcurrencyToken;

internal sealed class RenameComponentCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameComponentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameComponentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, component.Id, ComponentHandlers.EntityType, cancellationToken);

        component.Rename(name, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record UpdateComponentMetadataCommand(
    Guid Id,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateComponentMetadataCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateComponentMetadataCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateComponentMetadataCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateComponentMetadataCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        component.UpdateDescription(request.Description, actorId);
        component.ReplaceTags(request.Tags ?? [], actorId);
        component.ReplaceLinks(RequestMapping.ToLinks(request.Links), actorId);

        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeComponentOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeComponentOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeComponentOwnerCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeComponentOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeComponentOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, component.Name.ToString(), cancellationToken);

        component.ChangeOwner(request.OwnerId, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeComponentBlueprintCommand(Guid Id, Guid BlueprintId)
    : ICommand<ChangeComponentBlueprintCommand>;

internal sealed class ChangeComponentBlueprintCommandHandler(
    IComponentRepository repository,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeComponentBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeComponentBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);
        var blueprintType = await CatalogHandlerSupport.ResolveBlueprintTypeAsync(
            blueprints, request.BlueprintId, cancellationToken);

        component.ChangeBlueprint(request.BlueprintId, blueprintType, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeComponentLifecycleCommand(Guid Id, string Lifecycle)
    : ICommand<ChangeComponentLifecycleCommand>;

internal sealed class ChangeComponentLifecycleCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeComponentLifecycleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeComponentLifecycleCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        component.ChangeLifecycle(RequestMapping.ToLifecycleStage(request.Lifecycle), actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeComponentSoftwareSystemCommand(Guid Id, Guid SoftwareSystemId)
    : ICommand<ChangeComponentSoftwareSystemCommand>;

internal sealed class ChangeComponentSoftwareSystemCommandHandler(
    IComponentRepository repository,
    ISoftwareSystemRepository softwareSystems,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeComponentSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeComponentSoftwareSystemCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);
        await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(
            softwareSystems, request.SoftwareSystemId, cancellationToken);

        component.ChangeSoftwareSystem(request.SoftwareSystemId, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeComponentParentCommand(Guid Id, Guid? ParentComponentId)
    : ICommand<ChangeComponentParentCommand>;

internal sealed class ChangeComponentParentCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeComponentParentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeComponentParentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        IReadOnlyList<Guid> ancestorIds = [];
        if (request.ParentComponentId is { } parentId)
        {
            if (await repository.GetAsync(parentId, cancellationToken) is null)
                throw new NotFoundException(ComponentHandlers.EntityType, parentId);
            ancestorIds = await repository.GetAncestorIdsAsync(parentId, cancellationToken);
        }

        component.ChangeParent(request.ParentComponentId, ancestorIds, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ReplaceComponentDependenciesCommand(
    Guid Id,
    IReadOnlyList<CatalogDependencyDto> Dependencies)
    : ICommand<ReplaceComponentDependenciesCommand>;

internal sealed class ReplaceComponentDependenciesCommandHandler(
    IComponentRepository repository,
    IInstanceSpecRepository specs,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ReplaceComponentDependenciesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ReplaceComponentDependenciesCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        var dependencies = RequestMapping.ToDependencies(request.Dependencies);

        // Before the aggregate is touched, as an archive's guard is: a refusal must find nothing changed.
        await CatalogDependencyGuard.EnsureNoReadDependencyRemovedAsync(
            specs, EntityRef.To(CatalogEntityTypes.Component, component.Id), component.Dependencies, dependencies, cancellationToken);

        component.ReplaceDependencies(dependencies, actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsArchive)]
public sealed record ArchiveComponentCommand(Guid Id) : ICommand<ArchiveComponentCommand>;

internal sealed class ArchiveComponentCommandHandler(
    IComponentRepository repository,
    IInstanceSpecRepository specs,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveComponentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveComponentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        // Before the aggregate is touched, because a refusal that arrives after the entity has been
        // mutated relies on nothing having saved yet — true here, and a fragile thing to rely on.
        await CatalogArchiveGuard.EnsureNoLiveSpecReferencesAsync(
            specs,
            EntityRef.To(CatalogEntityTypes.Component, component.Id),
            $"'{component.Name}'",
            cancellationToken);

        component.Archive(actorId);
        repository.Update(component);
        return component.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsArchive)]
public sealed record RestoreComponentCommand(Guid Id) : ICommand<RestoreComponentCommand>;

internal sealed class RestoreComponentCommandHandler(
    IComponentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreComponentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreComponentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var component = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ComponentHandlers.EntityType, cancellationToken);

        component.Restore(actorId);
        repository.Update(component);
        return component.Id;
    }
}
