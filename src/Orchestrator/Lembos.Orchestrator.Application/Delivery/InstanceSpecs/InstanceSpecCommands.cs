using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

internal static class InstanceSpecHandlers
{
    internal const string EntityType = "InstanceSpec";

    internal static ValueTask<InstanceSpec> LoadAsync(
        IInstanceSpecReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType, spec => spec.SubjectRef, _ => SpecOf, ct);

    /// <summary>How a spec is named in a refusal: by its subject, which is the name the reader knows it by.</summary>
    internal static string SpecOf(string subjectName) => $"the spec of {subjectName}";

    /// <remarks>
    /// NotFound rather than a domain rejection: a version id that names nothing is a caller referring to something
    /// that is not there, which is a different answer from a refusal.
    /// </remarks>
    internal static async ValueTask<InstanceSpec> LoadDraftAsync(
        IInstanceSpecRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        Guid versionId,
        CancellationToken ct)
    {
        var spec = await LoadAsync(repository, ownership, id, ct);

        return spec.FindVersion(versionId) is null ? throw new NotFoundException("Instance Spec Version", versionId) : spec;
    }
}

/// <summary>
/// Creates the spec for a catalogue entry. One spec per entry: two would make "what does this need"
/// ambiguous, and an instance would have no basis for choosing between them.
/// </summary>
/// <param name="Type">An <c>InstanceSpecType</c> value: <c>Component</c> or <c>Resource</c>.</param>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record CreateInstanceSpecCommand(string Type, Guid SubjectId, Guid OwnerId)
    : ICommand<CreateInstanceSpecCommand>;

internal sealed class CreateInstanceSpecCommandHandler(
    IInstanceSpecRepository repository,
    IComponentRepository components,
    IResourceRepository resources,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateInstanceSpecCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateInstanceSpecCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var type = RequestMapping.ToEnum<InstanceSpecType>(request.Type, "instance spec type");

        // The subject has to exist before something declares how it runs. Checked against the right
        // catalogue aggregate for the type, so a resource id passed as a component is a not-found
        // rather than a spec pointing at nothing. Its name is kept for the refusals below, which a person reads.
        var (subjectRef, subjectName) = type switch
        {
            InstanceSpecType.Component => await components.GetAsync(request.SubjectId, cancellationToken) is { } component
                ? (component.ToRef(), component.Name)
                : throw new NotFoundException("Component", request.SubjectId),
            InstanceSpecType.Resource => await resources.GetAsync(request.SubjectId, cancellationToken) is { } resource
                ? (resource.ToRef(), resource.Name)
                : throw new NotFoundException("Resource", request.SubjectId),
            _ => throw new OrchestratorDomainException($"Unhandled instance spec type '{type}'.")
        };

        await ownership.EnsureReachesAsync(
            request.OwnerId, InstanceSpecHandlers.SpecOf(subjectName.ToString()), cancellationToken);

        if (await repository.GetBySubjectIdAsync(request.SubjectId, cancellationToken) is not null)
            throw new OrchestratorDomainException($"'{subjectName}' already has a spec.");

        var spec = new InstanceSpec(type, subjectRef, request.OwnerId, actorId);

        repository.Add(spec);
        return spec.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record ChangeInstanceSpecOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeInstanceSpecOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeInstanceSpecOwnerCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeInstanceSpecOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeInstanceSpecOwnerCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        await ownership.EnsureReachesAsync(
            request.OwnerId, spec.SubjectRef, InstanceSpecHandlers.SpecOf, cancellationToken);

        spec.ChangeOwner(request.OwnerId, principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>
/// Starts a version as a draft written against a blueprint version. The draft is empty, or holds everything that
/// <c>CopyFromVersionId</c> declares. After that, the draft is saved one section at a time, where the version is read
/// (ADR017). Nothing it says is checked against the blueprint until it is published, because refusing to save a
/// half-written draft would stop an author on the way to a shape that is fine.
/// </summary>
/// <remarks>
/// <para>Returns the new version's id — the caller cannot derive it.</para>
/// The blueprint version is asked for here rather than left for later, so no version is without the schema its values
/// are read and checked against.
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record StartInstanceSpecDraftCommand(
    Guid Id,
    string VersionTag,
    Guid BlueprintVersionId,
    Guid? CopyFromVersionId = null,
    string? Description = null) : ICommand<StartInstanceSpecDraftCommand>;

internal sealed class StartInstanceSpecDraftCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<StartInstanceSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(StartInstanceSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        var version = spec.StartDraftVersion(
            request.VersionTag,
            SpecVersionInputMapping.ToBlueprintVersionRef(request.BlueprintVersionId),
            request.CopyFromVersionId,
            request.Description,
            principal.PrincipalId);

        repository.Update(spec);
        return version.Id;
    }
}

/// <summary>
/// The blueprint version that a draft runs and is written against. The draft's values are kept. A value that the new
/// blueprint version does not accept is then reported in the draft's inputs section, and switching back loses nothing.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetInstanceSpecDraftBlueprintCommand(
    Guid Id,
    Guid VersionId,
    Guid BlueprintVersionId,
    long? ExpectedConcurrencyToken = null) : ICommand<SetInstanceSpecDraftBlueprintCommand>, IExpectsConcurrencyToken;

internal sealed class SetInstanceSpecDraftBlueprintCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetInstanceSpecDraftBlueprintCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetInstanceSpecDraftBlueprintCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.SetDraftBlueprint(
            request.VersionId,
            SpecVersionInputMapping.ToBlueprintVersionRef(request.BlueprintVersionId),
            principal.PrincipalId);

        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>
/// Where a draft asks to run, as a whole: each environment and its slots, and the path a release walks through them.
/// An environment that is kept keeps its overrides. An environment that is dropped loses its overrides.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetInstanceSpecDraftDeliveryCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<SpecPlacementInput>? Placement = null,
    ReleaseGraphInput? ReleaseGraph = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetInstanceSpecDraftDeliveryCommand>, IExpectsConcurrencyToken;

internal sealed class SetInstanceSpecDraftDeliveryCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetInstanceSpecDraftDeliveryCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetInstanceSpecDraftDeliveryCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.SetDraftDelivery(
            request.VersionId,
            SpecVersionInputMapping.ToPlacement(request.Placement),
            SpecVersionInputMapping.ToReleaseGraph(request.ReleaseGraph),
            principal.PrincipalId);

        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>
/// What a draft supplies for its blueprint's inputs, as a whole, in layers: the version's own values, what each
/// environment it is placed in supplies instead, and what each slot it runs in supplies over that. An environment or
/// slot with no entry overrides nothing.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetInstanceSpecDraftInputsCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<InputValueInput>? InputValues = null,
    IReadOnlyList<EnvironmentInputOverridesInput>? Overrides = null,
    IReadOnlyList<SlotInputOverridesInput>? SlotOverrides = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetInstanceSpecDraftInputsCommand>, IExpectsConcurrencyToken;

internal sealed class SetInstanceSpecDraftInputsCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetInstanceSpecDraftInputsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetInstanceSpecDraftInputsCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.SetDraftInputs(
            request.VersionId,
            SpecVersionInputMapping.ToInputValues(request.InputValues),
            SpecVersionInputMapping.ToOverrides(request.Overrides),
            SpecVersionInputMapping.ToSlotOverrides(request.SlotOverrides),
            principal.PrincipalId,
            SpecVersionInputMapping.ToRules(request.Overrides),
            SpecVersionInputMapping.ToSlotRules(request.SlotOverrides));

        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>What may be done to a resource's instance once nothing asks for it. A component has none.</summary>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetInstanceSpecDraftRetentionCommand(
    Guid Id,
    Guid VersionId,
    RetentionPolicyInput? Retention = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetInstanceSpecDraftRetentionCommand>, IExpectsConcurrencyToken;

internal sealed class SetInstanceSpecDraftRetentionCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetInstanceSpecDraftRetentionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetInstanceSpecDraftRetentionCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.SetDraftRetention(
            request.VersionId, SpecVersionInputMapping.ToRetentionPolicy(request.Retention), principal.PrincipalId);

        repository.Update(spec);
        return spec.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record SetInstanceSpecDraftNotesCommand(
    Guid Id,
    Guid VersionId,
    string? Description,
    long? ExpectedConcurrencyToken = null) : ICommand<SetInstanceSpecDraftNotesCommand>, IExpectsConcurrencyToken;

internal sealed class SetInstanceSpecDraftNotesCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetInstanceSpecDraftNotesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetInstanceSpecDraftNotesCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.SetDraftNotes(request.VersionId, request.Description, principal.PrincipalId);

        repository.Update(spec);
        return spec.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record RenameInstanceSpecDraftCommand(
    Guid Id,
    Guid VersionId,
    string VersionTag,
    long? ExpectedConcurrencyToken = null) : ICommand<RenameInstanceSpecDraftCommand>, IExpectsConcurrencyToken;

internal sealed class RenameInstanceSpecDraftCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameInstanceSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameInstanceSpecDraftCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadDraftAsync(
            repository, ownership, request.Id, request.VersionId, cancellationToken);

        spec.RenameDraftVersion(request.VersionId, request.VersionTag, principal.PrincipalId);

        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>
/// Abandons a draft version, removing it and freeing its tag.
/// </summary>
/// <remarks>
/// Removal rather than withdrawal: a version tag is unique within its spec whatever the existing
/// version's status is, so withdrawing an abandoned draft would reserve its tag permanently. Nothing
/// can have pinned a draft, so removing one breaks nothing.
/// <para>
/// It needs the archive permission rather than write, because removing something is a different authority from
/// making it. The deprecate and withdraw commands use the same split.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsArchive)]
public sealed record DiscardInstanceSpecDraftCommand(Guid Id, Guid VersionId)
    : ICommand<DiscardInstanceSpecDraftCommand>;

internal sealed class DiscardInstanceSpecDraftCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DiscardInstanceSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DiscardInstanceSpecDraftCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        if (spec.FindVersion(request.VersionId) is null)
            throw new NotFoundException("Instance Spec Version", request.VersionId);

        spec.DiscardDraftVersion(request.VersionId, principal.PrincipalId);

        repository.Update(spec);
        return request.VersionId;
    }
}

/// <summary>
/// Adds a version and publishes it in one step, making it the version that new workload instances resolve from.
/// </summary>
/// <remarks>Returns the new version's id — the caller cannot derive it.</remarks>
[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record PublishInstanceSpecVersionCommand(
    Guid Id,
    string VersionTag,
    Guid BlueprintVersionId,
    IReadOnlyList<InputValueInput>? InputValues = null,
    string? Description = null,
    /* the delivery decision */
    IReadOnlyList<PlacementIntentEntryInput>? Intent = null,
    RetentionPolicyInput? Retention = null,
    ReleaseGraphInput? ReleaseGraph = null) : ICommand<PublishInstanceSpecVersionCommand>;

internal sealed class PublishInstanceSpecVersionCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership,
    IInstanceSpecInputValidator parameters)
    : IRequestHandler<PublishInstanceSpecVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishInstanceSpecVersionCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // Mapped first, so the domain's own rules run before anything else — exactly one shape per
        // value, every template hole a resolvable reference. Then measured against the blueprint
        // they were written for, and only then written.
        var blueprintVersionRef = SpecVersionInputMapping.ToBlueprintVersionRef(request.BlueprintVersionId);
        var values = SpecVersionInputMapping.ToInputValues(request.InputValues);

        var intent = SpecVersionInputMapping.ToPlacementIntent(request.Intent);
        var releaseGraph = SpecVersionInputMapping.ToReleaseGraph(request.ReleaseGraph);
        var retention = SpecVersionInputMapping.ToRetentionPolicy(request.Retention);

        await parameters.EnsurePublishableAsync(
            spec, request.VersionTag, blueprintVersionRef, values, cancellationToken, intent, releaseGraph, retention);

        var version = spec.PublishNewVersion(
            request.VersionTag,
            blueprintVersionRef,
            request.Description,
            principal.PrincipalId,
            values,
            intent,
            retention,
            SpecVersionInputMapping.ToReleaseGraph(request.ReleaseGraph));

        repository.Update(spec);
        return version.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsWrite)]
public sealed record PublishInstanceSpecDraftCommand(Guid Id, Guid VersionId)
    : ICommand<PublishInstanceSpecDraftCommand>;

internal sealed class PublishInstanceSpecDraftCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership,
    IInstanceSpecInputValidator parameters)
    : IRequestHandler<PublishInstanceSpecDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishInstanceSpecDraftCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // The draft was allowed to be incoherent while it was being written. This is the transition
        // where that stops being acceptable, so it is checked here rather than where it was saved — all of
        // it, as publishing in one step checks it: the per-environment overrides fill the same inputs.
        if (spec.FindVersion(request.VersionId) is { } draft)
        {
            await parameters.EnsurePublishableAsync(
                spec, draft.VersionTag, draft.BlueprintVersionRef, draft.InputValues,
                cancellationToken, draft.Intent, draft.ReleaseGraph, draft.Retention);
        }

        spec.PublishVersion(request.VersionId, principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsArchive)]
public sealed record DeprecateInstanceSpecVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<DeprecateInstanceSpecVersionCommand>;

internal sealed class DeprecateInstanceSpecVersionCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecateInstanceSpecVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DeprecateInstanceSpecVersionCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        spec.DeprecateVersion(request.VersionId, request.Reason, principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}

[RequiresPermission(PermissionNames.CatalogComponentsArchive)]
public sealed record WithdrawInstanceSpecVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<WithdrawInstanceSpecVersionCommand>;

internal sealed class WithdrawInstanceSpecVersionCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<WithdrawInstanceSpecVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        WithdrawInstanceSpecVersionCommand request,
        CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        spec.WithdrawVersion(request.VersionId, request.Reason, principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>
/// Stops the subject's releases at the stops that the scope covers, until they are resumed (ADR015). The scope is
/// every stop, or only the stops into the named environments and stages. What is already deploying finishes.
/// Suspending again changes the scope and the reason.
/// </summary>
/// <param name="Id">The subject's spec.</param>
/// <param name="EnvironmentIds">
/// Environments to suspend releases into. When neither environments nor stages are given, every one is suspended.
/// </param>
/// <param name="Stages">
/// Stages to suspend releases into: <c>dev</c>, <c>test</c>, <c>staging</c>, <c>prod</c>.
/// </param>
[RequiresPermission(PermissionNames.DeliveryReleasesPromote)]
public sealed record SuspendInstanceSpecReleasesCommand(
    Guid Id,
    string Reason,
    IReadOnlyList<Guid>? EnvironmentIds = null,
    IReadOnlyList<string>? Stages = null) : ICommand<SuspendInstanceSpecReleasesCommand>;

internal sealed class SuspendInstanceSpecReleasesCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SuspendInstanceSpecReleasesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SuspendInstanceSpecReleasesCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        spec.SuspendReleases(request.Reason, request.EnvironmentIds, request.Stages, principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}

/// <summary>Lets the subject's releases continue, each from where it stopped.</summary>
[RequiresPermission(PermissionNames.DeliveryReleasesPromote)]
public sealed record ResumeInstanceSpecReleasesCommand(Guid Id) : ICommand<ResumeInstanceSpecReleasesCommand>;

internal sealed class ResumeInstanceSpecReleasesCommandHandler(
    IInstanceSpecRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ResumeInstanceSpecReleasesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResumeInstanceSpecReleasesCommand request, CancellationToken cancellationToken)
    {
        var spec = await InstanceSpecHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        spec.ResumeReleases(principal.PrincipalId);
        repository.Update(spec);
        return spec.Id;
    }
}
