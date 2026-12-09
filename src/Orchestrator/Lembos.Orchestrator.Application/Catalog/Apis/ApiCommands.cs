using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;

namespace Lembos.Orchestrator.Application.Catalog.Apis;

internal static class ApiHandlers
{
    internal const string EntityType = "Api";

    /// <summary>
    /// The Api, after a reach check, with <paramref name="versionId"/> on it. A missing version is NotFound, not a
    /// refusal, because the caller referred to something that is not there.
    /// </summary>
    internal static async ValueTask<Api> LoadDraftAsync(
        IApiRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        Guid versionId,
        CancellationToken ct)
    {
        var api = await CatalogHandlerSupport.LoadReachableAsync(repository.GetAsync, ownership, id, EntityType, ct);

        return api.FindVersion(versionId) is null ? throw new NotFoundException("API Version", versionId) : api;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record CreateApiCommand(
    string Name,
    Guid OwnerId,
    [property: AcceptedValues(typeof(ApiType))] string Type,
    [property: AcceptedValues(typeof(LifecycleStage))] string Lifecycle,
    Guid? SoftwareSystemId = null,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateApiCommand>;

internal sealed class CreateApiCommandHandler(
    IApiRepository repository,
    ISoftwareSystemRepository softwareSystems,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateApiCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateApiCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, null, ApiHandlers.EntityType, cancellationToken);

        // An Api may exist without a system — a shared contract can be catalogued before anyone owns it.
        if (request.SoftwareSystemId is { } systemId)
            await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(softwareSystems, systemId, cancellationToken);

        var api = new Api(
            name,
            request.OwnerId,
            RequestMapping.ToEnum<ApiType>(request.Type, "api type"),
            RequestMapping.ToLifecycleStage(request.Lifecycle),
            request.SoftwareSystemId,
            RequestMapping.ToMetadata(request.Description, request.Tags, request.Links),
            actorId);

        repository.Add(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record RenameApiCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameApiCommand>, IExpectsConcurrencyToken;

internal sealed class RenameApiCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameApiCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameApiCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await CatalogHandlerSupport.EnsureNameIsFreeAsync(
            repository.GetByQualifiedNameAsync, name, api.Id, ApiHandlers.EntityType, cancellationToken);

        api.Rename(name, actorId);
        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record UpdateApiMetadataCommand(
    Guid Id,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateApiMetadataCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateApiMetadataCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateApiMetadataCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateApiMetadataCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.UpdateDescription(request.Description, actorId);
        api.ReplaceTags(request.Tags ?? [], actorId);
        api.ReplaceLinks(RequestMapping.ToLinks(request.Links), actorId);

        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record ChangeApiOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeApiOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeApiOwnerCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeApiOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeApiOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, api.Name.ToString(), cancellationToken);

        api.ChangeOwner(request.OwnerId, actorId);
        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record ChangeApiTypeCommand(Guid Id, [property: AcceptedValues(typeof(ApiType))] string Type) : ICommand<ChangeApiTypeCommand>;

internal sealed class ChangeApiTypeCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeApiTypeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeApiTypeCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.ChangeType(RequestMapping.ToEnum<ApiType>(request.Type, "api type"), actorId);
        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record ChangeApiLifecycleCommand(Guid Id, [property: AcceptedValues(typeof(LifecycleStage))] string Lifecycle)
    : ICommand<ChangeApiLifecycleCommand>;

internal sealed class ChangeApiLifecycleCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeApiLifecycleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeApiLifecycleCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.ChangeLifecycle(RequestMapping.ToLifecycleStage(request.Lifecycle), actorId);
        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record ChangeApiSoftwareSystemCommand(Guid Id, Guid? SoftwareSystemId)
    : ICommand<ChangeApiSoftwareSystemCommand>;

internal sealed class ChangeApiSoftwareSystemCommandHandler(
    IApiRepository repository,
    ISoftwareSystemRepository softwareSystems,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeApiSoftwareSystemCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeApiSoftwareSystemCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        if (request.SoftwareSystemId is { } systemId)
            await CatalogHandlerSupport.EnsureSoftwareSystemExistsAsync(softwareSystems, systemId, cancellationToken);

        api.ChangeSoftwareSystem(request.SoftwareSystemId, actorId);
        repository.Update(api);
        return api.Id;
    }
}

/// <summary>
/// Starts a spec version as a draft: empty, or with the document that <c>CopyFromVersionId</c> carries. Everything
/// after that is saved one section at a time, in the same place where the version is read (ADR017).
/// </summary>
/// <remarks>Returns the new spec version's id. Unlike with other commands, the caller cannot work it out.</remarks>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record StartApiSpecDraftCommand(
    Guid Id,
    string VersionTag,
    Guid? CopyFromVersionId = null,
    string? Description = null) : ICommand<StartApiSpecDraftCommand>;

internal sealed class StartApiSpecDraftCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<StartApiSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(StartApiSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        var version = api.DraftSpecVersion(request.VersionTag, request.CopyFromVersionId, request.Description, actorId);

        repository.Update(api);
        return version.Id;
    }
}

/// <summary>
/// Adds a spec version and publishes it in one step.
/// </summary>
/// <remarks>Returns the new spec version's id. Unlike with other commands, the caller cannot work it out.</remarks>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record PublishApiSpecVersionCommand(
    Guid Id,
    string VersionTag,
    string? Content = null,
    string? ContentType = null,
    string? Url = null,
    string? Description = null) : ICommand<PublishApiSpecVersionCommand>;

internal sealed class PublishApiSpecVersionCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishApiSpecVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PublishApiSpecVersionCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        var version = api.PublishSpecVersion(
            request.VersionTag, request.Content, request.ContentType, request.Url, request.Description, actorId);

        // Published at once, so asked after: a refusal here rolls the whole command back.
        ApiReadinessCheck.Assess(api, version).EnsurePublishable(api.Describe(version));

        repository.Update(api);
        return version.Id;
    }
}

/// <summary>
/// Publishes a spec version that already exists as a draft.
/// </summary>
/// <remarks>
/// Distinct from <see cref="PublishApiSpecVersionCommand"/>, which <em>adds</em> a version and publishes it in one
/// step. Without this command, a draft could never be published. Both of the other commands construct a version, and
/// <c>AddVersion</c> refuses a tag that already exists. So publishing a drafted version under its own tag would be
/// refused as a duplicate, and the only way to publish would be to pick a different tag and leave the draft behind.
/// <para>
/// Takes the version tag, not the version id, because the tag is what a caller has. It is what they chose when they
/// drafted the version, what the version list shows, and what a consumer will pin to.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record PublishApiSpecDraftCommand(Guid Id, string VersionTag)
    : ICommand<PublishApiSpecDraftCommand>;

internal sealed class PublishApiSpecDraftCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishApiSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PublishApiSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        // NotFound rather than a domain rejection: a tag that names nothing is a caller referring to
        // something that is not there, which is a different answer from one the domain refused.
        var version = api.FindVersion(request.VersionTag)
            ?? throw new NotFoundException("API Version", request.VersionTag);

        // The whole reading, the parse of its document with it; the version itself enforces that only a draft may be
        // published, and says so.
        if (version.Status == VersionStatus.Draft)
            ApiReadinessCheck.Assess(api, version).EnsurePublishable(api.Describe(version));

        api.PublishVersion(version.Id, actorId);

        repository.Update(api);
        return version.Id;
    }
}

// ── A draft, section by section (ADR017) ──

/// <summary>
/// The document of a draft: inline, or a link to where it lives. The two are ways to carry one thing, so the pair is
/// sent whole. A draft that pointed at a URL and now carries a body loses the URL, and an omitted field cannot express
/// that.
/// </summary>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record SetApiSpecDraftDocumentCommand(
    Guid Id,
    Guid VersionId,
    string? Content = null,
    string? ContentType = null,
    string? Url = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetApiSpecDraftDocumentCommand>, IExpectsConcurrencyToken;

internal sealed class SetApiSpecDraftDocumentCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetApiSpecDraftDocumentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetApiSpecDraftDocumentCommand request, CancellationToken cancellationToken)
    {
        var api = await ApiHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        api.SetDraftDocument(request.VersionId, request.Content, request.ContentType, request.Url, principal.RequirePrincipalId());

        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record SetApiSpecDraftNotesCommand(
    Guid Id,
    Guid VersionId,
    string? Description,
    long? ExpectedConcurrencyToken = null) : ICommand<SetApiSpecDraftNotesCommand>, IExpectsConcurrencyToken;

internal sealed class SetApiSpecDraftNotesCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetApiSpecDraftNotesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetApiSpecDraftNotesCommand request, CancellationToken cancellationToken)
    {
        var api = await ApiHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        api.SetDraftNotes(request.VersionId, request.Description, principal.RequirePrincipalId());

        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record RenameApiSpecDraftCommand(Guid Id, Guid VersionId, string VersionTag, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameApiSpecDraftCommand>, IExpectsConcurrencyToken;

internal sealed class RenameApiSpecDraftCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameApiSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameApiSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var api = await ApiHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        api.RenameDraftSpecVersion(request.VersionId, request.VersionTag, principal.RequirePrincipalId());

        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record DiscardApiSpecDraftCommand(Guid Id, Guid VersionId) : ICommand<DiscardApiSpecDraftCommand>;

internal sealed class DiscardApiSpecDraftCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DiscardApiSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DiscardApiSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var api = await ApiHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        api.DiscardDraftSpecVersion(request.VersionId, principal.RequirePrincipalId());

        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisArchive)]
public sealed record ArchiveApiCommand(Guid Id) : ICommand<ArchiveApiCommand>;

internal sealed class ArchiveApiCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveApiCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveApiCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.Archive(actorId);
        repository.Update(api);
        return api.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogApisArchive)]
public sealed record RestoreApiCommand(Guid Id) : ICommand<RestoreApiCommand>;

internal sealed class RestoreApiCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreApiCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreApiCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.Restore(actorId);
        repository.Update(api);
        return api.Id;
    }
}
