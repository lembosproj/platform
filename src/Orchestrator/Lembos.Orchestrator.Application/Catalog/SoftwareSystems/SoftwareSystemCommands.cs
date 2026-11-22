using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;

namespace Lembos.Orchestrator.Application.Catalog.SoftwareSystems;

internal static class SoftwareSystemHandlers
{
    internal const string EntityType = "SoftwareSystem";
}

[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record CreateSoftwareSystemCommand(
    string Name,
    Guid OwnerId,
    Guid? BusinessDomainId = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateSoftwareSystemCommand>;

internal sealed class CreateSoftwareSystemCommandHandler(
    ISoftwareSystemRepository repository,
    IBusinessDomainRepository businessDomains,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateSoftwareSystemCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, null, SoftwareSystemHandlers.EntityType, cancellationToken);

        if (request.BusinessDomainId is { } domainId && await businessDomains.GetAsync(domainId, cancellationToken) is null)
            throw new NotFoundException("BusinessDomain", domainId);

        var system = new SoftwareSystem(
            name,
            request.OwnerId,
            request.BusinessDomainId,
            RequestMapping.ToMetadata(request.Description, request.Tags, request.Links),
            actorId);

        system = repository.Add(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record RenameSoftwareSystemCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameSoftwareSystemCommand>, IExpectsConcurrencyToken;

internal sealed class RenameSoftwareSystemCommandHandler(
    ISoftwareSystemRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameSoftwareSystemCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, system.Id, SoftwareSystemHandlers.EntityType, cancellationToken);

        system.Rename(name, actorId);
        repository.Update(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record UpdateSoftwareSystemMetadataCommand(
    Guid Id,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateSoftwareSystemMetadataCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateSoftwareSystemMetadataCommandHandler(
    ISoftwareSystemRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateSoftwareSystemMetadataCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateSoftwareSystemMetadataCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);

        system.UpdateDescription(request.Description, actorId);
        system.ReplaceTags(request.Tags ?? [], actorId);
        system.ReplaceLinks(RequestMapping.ToLinks(request.Links), actorId);

        repository.Update(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record ChangeSoftwareSystemOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeSoftwareSystemOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeSoftwareSystemOwnerCommandHandler(
    ISoftwareSystemRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeSoftwareSystemOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeSoftwareSystemOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, system.Name.ToString(), cancellationToken);

        system.ChangeOwner(request.OwnerId, actorId);
        repository.Update(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record ChangeSoftwareSystemBusinessDomainCommand(Guid Id, Guid? BusinessDomainId)
    : ICommand<ChangeSoftwareSystemBusinessDomainCommand>;

internal sealed class ChangeSoftwareSystemBusinessDomainCommandHandler(
    ISoftwareSystemRepository repository,
    IBusinessDomainRepository businessDomains,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeSoftwareSystemBusinessDomainCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeSoftwareSystemBusinessDomainCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);

        if (request.BusinessDomainId is { } domainId && await businessDomains.GetAsync(domainId, cancellationToken) is null)
            throw new NotFoundException("BusinessDomain", domainId);

        system.ChangeBusinessDomain(request.BusinessDomainId, actorId);
        repository.Update(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsArchive)]
public sealed record ArchiveSoftwareSystemCommand(Guid Id)
    : ICommand<ArchiveSoftwareSystemCommand>;

internal sealed class ArchiveSoftwareSystemCommandHandler(
    ISoftwareSystemRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveSoftwareSystemCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);

        system.Archive(actorId);
        repository.Update(system);
        return system.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogSystemsArchive)]
public sealed record RestoreSoftwareSystemCommand(Guid Id)
    : ICommand<RestoreSoftwareSystemCommand>;

internal sealed class RestoreSoftwareSystemCommandHandler(
    ISoftwareSystemRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreSoftwareSystemCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var system = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, SoftwareSystemHandlers.EntityType, cancellationToken);

        system.Restore(actorId);
        repository.Update(system);
        return system.Id;
    }
}
