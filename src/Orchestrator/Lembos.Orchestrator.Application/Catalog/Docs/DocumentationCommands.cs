using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Catalog.Docs;

// ── Setting the source and asking for a read ──
//
// A command per type of entity, because each is under its entity's own write permission, which a request declares
// (ADR006). The handlers share one body.

/// <summary>What setting an entity's documentation source carries, whichever entity it is.</summary>
public interface ISetDocumentationSource
{
    /// <summary>The entity whose documentation it is.</summary>
    Guid Id { get; }

    /// <summary>The Git repository, as it is cloned. Null or empty, with the rest, removes the source.</summary>
    string? Repository { get; }

    /// <summary>The branch or tag that is read.</summary>
    string? Ref { get; }

    /// <summary>The folder of Markdown in the repository; empty for its root.</summary>
    string? Folder { get; }
}

/// <summary>Asking for an entity's documentation to be read again, whichever entity it is.</summary>
public interface IRefreshDocumentation
{
    Guid Id { get; }
}

/// <summary>
/// Sets where the business domain's documentation is read from, and reads it. An empty repository removes it.
/// </summary>
[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record SetBusinessDomainDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetBusinessDomainDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetBusinessDomainDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, CatalogEntityTypes.BusinessDomain), IRequestHandler<SetBusinessDomainDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetBusinessDomainDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>
/// Sets where the software system's documentation is read from, and reads it. An empty repository removes it.
/// </summary>
[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record SetSoftwareSystemDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetSoftwareSystemDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetSoftwareSystemDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, CatalogEntityTypes.SoftwareSystem), IRequestHandler<SetSoftwareSystemDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetSoftwareSystemDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>Sets where the component's documentation is read from, and reads it. An empty repository removes it.</summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetComponentDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetComponentDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetComponentDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, CatalogEntityTypes.Component), IRequestHandler<SetComponentDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetComponentDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>Sets where the API's documentation is read from, and reads it. An empty repository removes it.</summary>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record SetApiDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetApiDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetApiDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, CatalogEntityTypes.Api), IRequestHandler<SetApiDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetApiDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>Sets where the resource's documentation is read from, and reads it. An empty repository removes it.</summary>
[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record SetResourceDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetResourceDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetResourceDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, CatalogEntityTypes.Resource), IRequestHandler<SetResourceDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetResourceDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>
/// Sets where the blueprint's documentation is read from, and reads it. It is the blueprint's, not a version's. An
/// empty repository removes it.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SetBlueprintDocumentationSourceCommand(Guid Id, string? Repository, string? Ref, string? Folder)
    : ICommand<SetBlueprintDocumentationSourceCommand>, ISetDocumentationSource;

internal sealed class SetBlueprintDocumentationSourceCommandHandler(DocumentationSubjects subjects)
    : SetDocumentationSourceHandler(subjects, InfrastructureEntityTypes.Blueprint), IRequestHandler<SetBlueprintDocumentationSourceCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetBlueprintDocumentationSourceCommand request, CancellationToken cancellationToken) =>
        SetAsync(request, cancellationToken);
}

/// <summary>Reads the business domain's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.CatalogDomainsWrite)]
public sealed record RefreshBusinessDomainDocumentationCommand(Guid Id)
    : ICommand<RefreshBusinessDomainDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshBusinessDomainDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, CatalogEntityTypes.BusinessDomain), IRequestHandler<RefreshBusinessDomainDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshBusinessDomainDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <summary>Reads the software system's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.CatalogSystemsWrite)]
public sealed record RefreshSoftwareSystemDocumentationCommand(Guid Id)
    : ICommand<RefreshSoftwareSystemDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshSoftwareSystemDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, CatalogEntityTypes.SoftwareSystem), IRequestHandler<RefreshSoftwareSystemDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshSoftwareSystemDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <summary>Reads the component's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record RefreshComponentDocumentationCommand(Guid Id)
    : ICommand<RefreshComponentDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshComponentDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, CatalogEntityTypes.Component), IRequestHandler<RefreshComponentDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshComponentDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <summary>Reads the API's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record RefreshApiDocumentationCommand(Guid Id)
    : ICommand<RefreshApiDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshApiDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, CatalogEntityTypes.Api), IRequestHandler<RefreshApiDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshApiDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <summary>Reads the resource's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.CatalogResourcesWrite)]
public sealed record RefreshResourceDocumentationCommand(Guid Id)
    : ICommand<RefreshResourceDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshResourceDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, CatalogEntityTypes.Resource), IRequestHandler<RefreshResourceDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshResourceDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <summary>Reads the blueprint's documentation again, from the source it names.</summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RefreshBlueprintDocumentationCommand(Guid Id)
    : ICommand<RefreshBlueprintDocumentationCommand>, IRefreshDocumentation;

internal sealed class RefreshBlueprintDocumentationCommandHandler(DocumentationSubjects subjects)
    : RefreshDocumentationHandler(subjects, InfrastructureEntityTypes.Blueprint), IRequestHandler<RefreshBlueprintDocumentationCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RefreshBlueprintDocumentationCommand request, CancellationToken cancellationToken) =>
        RefreshAsync(request, cancellationToken);
}

/// <remarks>
/// Not a handler itself: the assembly scan registers every class that implements one, and an open base cannot be made.
/// Returns the entity's id, as every catalog edit does, so a mutation re-reads the entity whose documentation changed.
/// </remarks>
internal abstract class SetDocumentationSourceHandler(DocumentationSubjects subjects, string entityType)
{
    protected async ValueTask<Guid> SetAsync(ISetDocumentationSource request, CancellationToken cancellationToken)
    {
        var subject = EntityRef.To(entityType, request.Id);
        var actorId = await subjects.EnsureReachesAsync(subject, cancellationToken);

        var source = string.IsNullOrWhiteSpace(request.Repository)
            ? null
            : new DocumentationSource(request.Repository, request.Ref ?? string.Empty, request.Folder);

        var documentation = await subjects.Documentation.GetBySubjectAsync(subject, cancellationToken);

        if (documentation is null)
        {
            if (source is null)
                return request.Id;

            documentation = subjects.Documentation.Add(Documentation.Of(subject, actorId));
        }
        else
        {
            subjects.Documentation.Update(documentation);
        }

        documentation.SetSource(source, actorId);

        // The private repository's files go with the source: no read comes to remove them later. Before the save, so a
        // save that fails leaves a page saying to read again rather than files nothing points at.
        if (source is null)
        {
            await subjects.Store.RemoveAllButAsync(documentation.Id, documentation.KeptReads, cancellationToken);
            await subjects.Index.RemoveAsync(documentation.Id, cancellationToken);
        }

        return request.Id;
    }
}

internal abstract class RefreshDocumentationHandler(DocumentationSubjects subjects, string entityType)
{
    protected async ValueTask<Guid> RefreshAsync(IRefreshDocumentation request, CancellationToken cancellationToken)
    {
        var subject = EntityRef.To(entityType, request.Id);
        var actorId = await subjects.EnsureReachesAsync(subject, cancellationToken);

        var documentation = await subjects.Documentation.GetBySubjectAsync(subject, cancellationToken)
                            ?? throw new OrchestratorDomainException("No documentation source is set, so there is nothing to read.");

        documentation.RequestRead(actorId);
        subjects.Documentation.Update(documentation);
        return request.Id;
    }
}

/// <summary>
/// Reads again the documentation that a push to a repository touched: every source on that repository and ref whose
/// folder holds a changed file. Returns how many reads were asked for, which is zero when no source was touched.
/// </summary>
/// <param name="Repository">
/// The repository that was pushed to, in any form Git clones: <c>https://host/path</c>, <c>ssh://git@host/path</c> or
/// <c>git@host:path</c>, with or without <c>.git</c>.
/// </param>
/// <param name="Ref">The branch or tag that was pushed, with or without <c>refs/heads/</c> or <c>refs/tags/</c>.</param>
/// <param name="ChangedPaths">
/// The files the push changed, from the repository's root. Null or empty when they are not known: every source on the
/// repository and ref is then read.
/// </param>
/// <remarks>
/// Deliberately without the ownership reach check: one repository serves several teams, and asking for a read changes
/// no documentation and reads only what each source already names (ADR021).
/// </remarks>
[RequiresPermission(PermissionNames.CatalogDocumentationRefresh)]
public sealed record RefreshDocumentationOnPushCommand(
    string Repository,
    string Ref,
    IReadOnlyList<string>? ChangedPaths = null) : ICommand<RefreshDocumentationOnPushCommand, int>;

internal sealed class RefreshDocumentationOnPushCommandHandler(
    IDocumentationRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RefreshDocumentationOnPushCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(RefreshDocumentationOnPushCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var push = new DocumentationPush(request.Repository, request.Ref, request.ChangedPaths ?? []);
        var touched = await repository.GetTouchedByAsync(push, cancellationToken);

        foreach (var documentation in touched)
        {
            documentation.RequestRead(actorId);
            repository.Update(documentation);
        }

        return touched.Count;
    }
}

/// <summary>
/// The entities that have documentation, found by type: whether one exists, and whether the caller reaches it
/// (ADR006).
/// </summary>
internal sealed class DocumentationSubjects(
    IDocumentationRepository documentation,
    IBusinessDomainRepository domains,
    ISoftwareSystemRepository systems,
    IComponentRepository components,
    IApiRepository apis,
    IResourceRepository resources,
    IBlueprintRepository blueprints,
    IDocumentationStore store,
    IDocumentationIndex index,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal)
{
    public IDocumentationRepository Documentation => documentation;

    public IDocumentationStore Store => store;

    public IDocumentationIndex Index => index;

    /// <summary>Refuses an entity that does not exist or that the caller does not reach, and names the caller.</summary>
    public async ValueTask<Guid> EnsureReachesAsync(EntityRef subject, CancellationToken ct)
    {
        var actorId = principal.RequirePrincipalId();

        var (ownerId, name) = subject.Type switch
        {
            CatalogEntityTypes.BusinessDomain => Of(await domains.GetAsync(subject.Id, ct)),
            CatalogEntityTypes.SoftwareSystem => Of(await systems.GetAsync(subject.Id, ct)),
            CatalogEntityTypes.Component => Of(await components.GetAsync(subject.Id, ct)),
            CatalogEntityTypes.Api => Of(await apis.GetAsync(subject.Id, ct)),
            CatalogEntityTypes.Resource => Of(await resources.GetAsync(subject.Id, ct)),
            InfrastructureEntityTypes.Blueprint => (await blueprints.GetAsync(subject.Id, ct)) is { } blueprint
                ? (blueprint.OwnerId, blueprint.Name.ToString())
                : default((Guid, string)?),
            _ => throw new OrchestratorDomainException($"{subject.Type} has no documentation.")
        } ?? throw new NotFoundException(subject.Type, subject.Id);

        await ownership.EnsureReachesAsync(ownerId, name, ct);
        return actorId;
    }

    private static (Guid OwnerId, string Name)? Of(ICatalogEntity? entity) =>
        entity is null ? null : (entity.OwnerId, entity.Name.ToString());
}

// ── Reads, as the Worker and the trigger table run them ──

/// <summary>
/// Starts the read an ask waits for, when no other read of the documentation runs (ADR018's rule for checks). The
/// read's own start runs it on the Worker. Null when none is started.
/// </summary>
/// <remarks>
/// It also removes what earlier reads left in the store beside the snapshot shown now: the snapshot that one replaced,
/// and the files of a read that never finished. They are removed here, once nothing points at them, rather than when a
/// read is recorded, when the database does not yet say which snapshot is shown.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record StartDocumentationReadCommand(Guid DocumentationId)
    : ICommand<StartDocumentationReadCommand, Guid?>;

internal sealed class StartDocumentationReadCommandHandler(
    IDocumentationRepository repository,
    IDocumentationStore store,
    TimeProvider clock) : IRequestHandler<StartDocumentationReadCommand, ValueTask<Guid?>>
{
    public async ValueTask<Guid?> Handle(StartDocumentationReadCommand request, CancellationToken cancellationToken)
    {
        if (await repository.GetByIdAsync(request.DocumentationId, cancellationToken) is not { } documentation)
            return null;

        var readId = documentation.StartRead(clock.GetUtcNow());

        if (readId is null)
            return null;

        await store.RemoveAllButAsync(documentation.Id, documentation.KeptReads, cancellationToken);

        repository.Update(documentation);
        return readId;
    }
}

/// <summary>Starts a documentation read in this service: deciding needs only this service's own state.</summary>
internal sealed class StartDocumentationReadTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.StartDocumentationRead;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (StartDocumentationReadRequest)argument;

        acting.TurnOn();

        await mediator.Send(new StartDocumentationReadCommand(request.DocumentationId), cancellationToken);
    }
}

/// <summary>One file of a read, with its content.</summary>
/// <param name="Index">Where the file is kept in the snapshot. The read numbers its files from zero.</param>
/// <param name="Content">The file's bytes, in base64.</param>
public sealed record DocumentationFileContentInput(int Index, string Content);

/// <summary>
/// Keeps files of a running documentation read, before the read is recorded. Files of a read that is not the one
/// running are dropped. Returns how many files were kept.
/// </summary>
/// <remarks>
/// Kept in the transcript store under the read, so nothing is shown until the read that sent them is recorded, and a
/// file sent again replaces itself (ADR013).
/// </remarks>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record StageDocumentationFilesCommand(
    Guid DocumentationId,
    Guid ReadId,
    IReadOnlyList<DocumentationFileContentInput> Files) : ICommand<StageDocumentationFilesCommand, int>;

internal sealed class StageDocumentationFilesCommandHandler(IDocumentationReader documentation, IDocumentationStore store)
    : IRequestHandler<StageDocumentationFilesCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(StageDocumentationFilesCommand request, CancellationToken cancellationToken)
    {
        var read = await documentation.GetByIdAsync(request.DocumentationId, cancellationToken)
                   ?? throw new NotFoundException("Documentation", request.DocumentationId);

        if (read.ReadId != request.ReadId)
            return 0;

        foreach (var file in request.Files)
        {
            if (file.Index < 0)
                throw new OrchestratorDomainException("A file is kept at a place numbered from zero.");

            byte[] content;

            try
            {
                content = Convert.FromBase64String(file.Content);
            }
            catch (FormatException)
            {
                throw new OrchestratorDomainException($"The file kept at {file.Index} is not base64.");
            }

            await store.WriteAsync(read.Id, request.ReadId, file.Index, content, cancellationToken);
        }

        return request.Files.Count;
    }
}

/// <summary>One page or image a read found, as the snapshot lists it.</summary>
/// <param name="Index">Where its content was kept by <c>stageDocumentationFiles</c>.</param>
/// <param name="Path">Its path in the folder, with forward slashes.</param>
/// <param name="Title">A page's first heading; null for an image.</param>
/// <param name="Bytes">Its size.</param>
public sealed record DocumentationFileInput(int Index, string Path, string? Title, long Bytes);

/// <summary>The source a read was made of, as it was when the read began.</summary>
public sealed record DocumentationSourceInput(string Repository, string Ref, string? Folder);

/// <summary>
/// Records how a documentation read ended: the commit and files it found, which become the documentation shown, or
/// why it failed, which is shown above the documentation read before. A read that is not the one running records
/// nothing.
/// </summary>
/// <param name="ReadFrom">The source the read checked out. A source changed since is read again, not taken.</param>
/// <param name="Commit">The commit the ref named. Null when the read failed.</param>
/// <param name="Files">The pages and images, each staged before. Null when the read failed.</param>
/// <param name="Failure">Why the read failed. Null when it succeeded.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordDocumentationReadCommand(
    Guid DocumentationId,
    Guid ReadId,
    DocumentationSourceInput ReadFrom,
    string? Commit = null,
    IReadOnlyList<DocumentationFileInput>? Files = null,
    string? Failure = null) : ICommand<RecordDocumentationReadCommand, bool>;

internal sealed class RecordDocumentationReadCommandHandler(
    IDocumentationRepository repository,
    IDocumentationIndex index,
    DocumentationLimits limits,
    TimeProvider clock,
    ICurrentPrincipal principal) : IRequestHandler<RecordDocumentationReadCommand, ValueTask<bool>>
{
    public async ValueTask<bool> Handle(RecordDocumentationReadCommand request, CancellationToken cancellationToken)
    {
        var documentation = await repository.GetByIdAsync(request.DocumentationId, cancellationToken)
                            ?? throw new NotFoundException("Documentation", request.DocumentationId);

        var readFrom = new DocumentationSource(request.ReadFrom.Repository, request.ReadFrom.Ref, request.ReadFrom.Folder);

        var recorded = request.Failure is { } failure
            ? documentation.FailRead(request.ReadId, readFrom, failure, clock.GetUtcNow(), principal.PrincipalId)
            : documentation.CompleteRead(
                request.ReadId,
                readFrom,
                request.Commit ?? throw new OrchestratorDomainException("A read that succeeded names the commit it read."),
                [
                    .. (request.Files ?? []).Select(file => new DocumentationFile(
                        file.Index, DocumentationSnapshot.Normalize(file.Path), file.Title?.Trim(), file.Bytes))
                ],
                limits,
                clock.GetUtcNow(),
                principal.PrincipalId);

        repository.Update(documentation);

        // In the same save as the snapshot, so search never names a page that is not the one shown.
        if (recorded && request.Failure is null)
            await index.IndexAsync(documentation, cancellationToken);

        return recorded;
    }
}
