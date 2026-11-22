using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

internal static class BlueprintHandlers
{
    internal const string EntityType = "Blueprint";

    internal static string Describe(Blueprint blueprint) => blueprint.Name.ToString();

    internal static ValueTask<Blueprint> LoadAsync(
        IBlueprintReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType, Describe, ct);

    internal static ToolChoice? ToChoice(ToolChoiceDto? choice) =>
        choice is null
            ? null
            : new ToolChoice(
                RequestMapping.ToEnum<BlueprintToolType>(choice.Type, "tool type"),
                choice.Version,
                choice.State is { } state ? ToState(state) : null);

    /// <summary>Where a level keeps its state. It refuses a field that only another backend takes.</summary>
    internal static TerraformState ToState(TerraformStateDto state)
    {
        var type = RequestMapping.ToEnum<TerraformStateType>(state.Type, "state type");

        string[] given =
        [
            .. new (string Name, bool Given, bool Takes)[]
                {
                    ("key", !string.IsNullOrWhiteSpace(state.Key), type != TerraformStateType.Platform),
                    ("prefix", !string.IsNullOrWhiteSpace(state.Prefix),
                        type is TerraformStateType.S3 or TerraformStateType.AzureRm or TerraformStateType.Gcs),
                    ("lockTable", !string.IsNullOrWhiteSpace(state.LockTable), type == TerraformStateType.S3),
                    ("lockfile", state.Lockfile, type == TerraformStateType.S3),
                    ("namespace", !string.IsNullOrWhiteSpace(state.Namespace), type == TerraformStateType.Kubernetes)
                }
                .Where(field => field.Given && !field.Takes)
                .Select(field => field.Name)
        ];

        if (given.Length > 0)
            throw new OrchestratorDomainException($"State kept as {type} takes no {string.Join(" or ", given)}.");

        if (type != TerraformStateType.Platform && string.IsNullOrWhiteSpace(state.Key))
            throw new OrchestratorDomainException($"State kept as {type} names the key of the target that keeps it.");

        if (state.Lockfile && !string.IsNullOrWhiteSpace(state.LockTable))
            throw new OrchestratorDomainException("S3 state is locked in a table or by a lockfile, not both.");

        return type switch
        {
            TerraformStateType.S3 => new S3State(
                TargetKey.Parse(state.Key!),
                state.Lockfile ? new LockfileLock()
                : string.IsNullOrWhiteSpace(state.LockTable) ? null
                : new DynamoTableLock(state.LockTable),
                state.Prefix),
            TerraformStateType.Kubernetes => new KubernetesState(TargetKey.Parse(state.Key!), state.Namespace),
            TerraformStateType.AzureRm => new AzureRmState(TargetKey.Parse(state.Key!), state.Prefix),
            TerraformStateType.Gcs => new GcsState(TargetKey.Parse(state.Key!), state.Prefix),
            _ => TerraformState.Platform
        };
    }

    internal static async ValueTask EnsureNameIsFreeAsync(
        IBlueprintReader repository,
        Domain.SeedWork.QualifiedName name,
        Guid? exceptId,
        CancellationToken ct)
    {
        var existing = await repository.GetByQualifiedNameAsync(name, ct);
        if (existing is not null && existing.Id != exceptId)
            throw new OrchestratorDomainException($"A blueprint named '{name}' already exists.");
    }
}

/// <param name="Type">A <c>BlueprintType</c> value: <c>Resource</c>, <c>Component</c>, or <c>Environment</c>.</param>
/// <param name="ToolType">A <c>BlueprintToolType</c> value, such as <c>Terraform</c> or <c>Helm</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record CreateBlueprintCommand(
    string Name,
    Guid OwnerId,
    string Type,
    string ToolType,
    string? Description = null) : ICommand<CreateBlueprintCommand>;

internal sealed class CreateBlueprintCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await BlueprintHandlers.EnsureNameIsFreeAsync(repository, name, null, cancellationToken);

        var blueprint = Blueprint.For(
            RequestMapping.ToEnum<BlueprintType>(request.Type, "blueprint type"),
            name,
            RequestMapping.ToEnum<BlueprintToolType>(request.ToolType, "tool type"),
            request.OwnerId,
            request.Description,
            actorId);

        repository.Add(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RenameBlueprintCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameBlueprintCommand>, IExpectsConcurrencyToken;

internal sealed class RenameBlueprintCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await BlueprintHandlers.EnsureNameIsFreeAsync(repository, name, blueprint.Id, cancellationToken);

        blueprint.Rename(name, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateBlueprintDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateBlueprintDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateBlueprintDescriptionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateBlueprintDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdateBlueprintDescriptionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.UpdateDescription(request.Description, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record ChangeBlueprintToolTypeCommand(Guid Id, string ToolType)
    : ICommand<ChangeBlueprintToolTypeCommand>;

internal sealed class ChangeBlueprintToolTypeCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeBlueprintToolTypeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeBlueprintToolTypeCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.ChangeToolType(RequestMapping.ToEnum<BlueprintToolType>(request.ToolType, "tool type"), actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record ChangeBlueprintOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeBlueprintOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeBlueprintOwnerCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeBlueprintOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeBlueprintOwnerCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, blueprint.Name.ToString(), cancellationToken);

        blueprint.ChangeOwner(request.OwnerId, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Abandons a draft version, removing it and freeing its tag.
/// </summary>
/// <remarks>
/// It removes the draft rather than withdrawing it. A version tag is unique within its blueprint, whatever the
/// existing version's status is. So withdrawing an abandoned draft would reserve its tag permanently. Nothing can
/// have pinned a draft, so removing one breaks nothing.
/// <para>
/// It needs the archive permission rather than write, because removing something is a different authority from
/// making it.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsArchive)]
public sealed record DiscardBlueprintDraftVersionCommand(Guid Id, Guid VersionId)
    : ICommand<DiscardBlueprintDraftVersionCommand>;

internal sealed class DiscardBlueprintDraftVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DiscardBlueprintDraftVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DiscardBlueprintDraftVersionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        if (blueprint.FindVersion(request.VersionId) is null)
            throw new NotFoundException("Blueprint Version", request.VersionId);

        blueprint.DiscardDraftVersion(request.VersionId, actorId);

        repository.Update(blueprint);
        return request.VersionId;
    }
}

/// <summary>
/// Publishes a draft. This is the only way a version is published. Publishing requires a check to have found the
/// version's artifact, and only a stored draft has been checked.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record PublishExistingBlueprintVersionCommand(Guid Id, Guid VersionId)
    : ICommand<PublishExistingBlueprintVersionCommand>;

internal sealed class PublishExistingBlueprintVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishExistingBlueprintVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishExistingBlueprintVersionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // The whole reading, the other blueprints' part with it; the aggregate asks its own part again as it publishes.
        if (blueprint.FindVersion(request.VersionId) is { Status: VersionStatus.Draft } draft)
        {
            (await BlueprintReadinessCheck.AssessAsync(repository, blueprint, draft, cancellationToken))
                .EnsurePublishable(blueprint.Describe(draft));
        }

        blueprint.PublishVersion(request.VersionId, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record DeprecateBlueprintVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<DeprecateBlueprintVersionCommand>;

internal sealed class DeprecateBlueprintVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecateBlueprintVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DeprecateBlueprintVersionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.DeprecateVersion(request.VersionId, request.Reason, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record WithdrawBlueprintVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<WithdrawBlueprintVersionCommand>;

internal sealed class WithdrawBlueprintVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<WithdrawBlueprintVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        WithdrawBlueprintVersionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.WithdrawVersion(request.VersionId, request.Reason, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record ReactivateBlueprintVersionCommand(Guid Id, Guid VersionId)
    : ICommand<ReactivateBlueprintVersionCommand>;

internal sealed class ReactivateBlueprintVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ReactivateBlueprintVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ReactivateBlueprintVersionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.ReactivateVersion(request.VersionId, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>Records the outcome of checking whether a version's artifact can be fetched.</summary>
/// <remarks>
/// The connection check sends this. It runs as the platform rather than as a person, so it goes through the system
/// principal and skips the ownership reach check. Ownership reach has no meaning for background work. A version that
/// cannot be fetched must stop being offered <em>before</em> an instance pins it, rather than fail during a
/// deployment.
/// </remarks>
/// <param name="Status">
/// A <c>BlueprintVersionAvailability</c> value, such as <c>Available</c> or <c>NotFound</c>.
/// </param>
/// <param name="Fetched">What each fetch step of the check found. <paramref name="Status"/> is made from these.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordBlueprintVersionAvailabilityCommand(
    Guid Id,
    Guid VersionId,
    string Status,
    string? Message = null,
    string? ResolvedDigest = null,
    IReadOnlyList<FetchedArtifactDto>? Fetched = null) : ICommand<RecordBlueprintVersionAvailabilityCommand>;

/// <summary>What one fetch step of a version's check found.</summary>
/// <param name="Status">A <c>BlueprintVersionAvailability</c> value.</param>
public sealed record FetchedArtifactDto(WorkflowStepRef Step, string Status, string? Message = null, string? Digest = null);

internal sealed class RecordBlueprintVersionAvailabilityCommandHandler(
    IBlueprintRepository repository,
    ISourceInterfaceRepository observations,
    CheckStepResolver steps,
    ICurrentPrincipal principal)
    : IRequestHandler<RecordBlueprintVersionAvailabilityCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordBlueprintVersionAvailabilityCommand request,
        CancellationToken cancellationToken)
    {
        var blueprint = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(BlueprintHandlers.EntityType, request.Id);
        var status = RequestMapping.ToEnum<BlueprintVersionAvailability>(request.Status, "availability status");
        var subject = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, request.VersionId);

        List<(CheckStepContext Check, FetchArtifactReport Report)> fetched = [];

        foreach (var fetch in request.Fetched ?? [])
        {
            if (await steps.OpenAsync(fetch.Step, subject, cancellationToken) is { } check)
            {
                fetched.Add((check, new FetchArtifactReport(
                    RequestMapping.ToEnum<BlueprintVersionAvailability>(fetch.Status, "availability status"),
                    fetch.Message,
                    fetch.Digest)));
            }
        }

        // Each level's own answer beside the version's one: an environment blueprint's levels each show their own.
        ArtifactFound? FoundAt(bool slot) => fetched
            .Where(each => (each.Check.StepKey == CheckConnectionWorkflow.StepKeys.FetchSlot) == slot)
            .Select(each => new ArtifactFound(each.Report.Availability, each.Report.Message))
            .FirstOrDefault();

        blueprint.RecordVersionAvailability(
            request.VersionId,
            status,
            request.Message,
            request.ResolvedDigest,
            DateTimeOffset.UtcNow,
            fetched.Count == 0 ? null : fetched[0].Check.AskedUpTo,
            FoundAt(slot: false),
            FoundAt(slot: true),
            fetched.Count == 0 ? null : fetched[0].Check.Execution.Id);

        foreach (var (check, report) in fetched)
            check.Complete(report, principal.PrincipalId);

        // A draft's artifact found is read by an inspect of its level, which the check asks for here: reading is no
        // check's work (ADR018). Only what a check found, never what other work recorded.
        if (blueprint.FindVersion(request.VersionId) is { Status: VersionStatus.Draft } version)
        {
            foreach (var (check, report) in fetched.Where(each => each.Report.Availability == BlueprintVersionAvailability.Available))
            {
                var level = check.StepKey == CheckConnectionWorkflow.StepKeys.FetchSlot ? EnvironmentLevel.Slot : version.OwnLevel;
                await SourceReadingRequester.RequestAsync(observations, version, level, principal.PrincipalId, cancellationToken);
            }
        }

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Asks for a version's artifact to be checked again. For example, a draft whose repository has since been given a
/// credential, or a published version that somebody suspects has moved.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RequestBlueprintVersionCheckCommand(Guid Id, Guid VersionId)
    : ICommand<RequestBlueprintVersionCheckCommand>;

internal sealed class RequestBlueprintVersionCheckCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RequestBlueprintVersionCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RequestBlueprintVersionCheckCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.RequestVersionCheck(request.VersionId, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsArchive)]
public sealed record DeprecateBlueprintCommand(Guid Id, string Reason)
    : ICommand<DeprecateBlueprintCommand>;

internal sealed class DeprecateBlueprintCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecateBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DeprecateBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.Deprecate(request.Reason, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsArchive)]
public sealed record ArchiveBlueprintCommand(Guid Id, string Reason)
    : ICommand<ArchiveBlueprintCommand>;

internal sealed class ArchiveBlueprintCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.Archive(request.Reason, actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsArchive)]
public sealed record RestoreBlueprintCommand(Guid Id) : ICommand<RestoreBlueprintCommand>;

internal sealed class RestoreBlueprintCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreBlueprintCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        blueprint.Restore(actorId);
        repository.Update(blueprint);
        return blueprint.Id;
    }
}
