using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// A draft is edited where it is read, one section at a time: each command here is one sheet's save, so two
// people editing different sections of the same draft do not overwrite each other, and the audit trail says
// what each act changed. Publishing is a separate command, and the only irreversible one.

/// <summary>
/// Starts a version as a draft, with a tag and either the content of the version it copies or nothing.
/// <para>Returns the new version's id, because the caller cannot work it out.</para>
/// </summary>
/// <param name="CopyFromVersionId">A version of the same blueprint whose content this starts from.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record DraftBlueprintVersionCommand(
    Guid Id,
    string VersionTag,
    Guid? CopyFromVersionId = null,
    string? Description = null) : ICommand<DraftBlueprintVersionCommand>;

internal sealed class DraftBlueprintVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DraftBlueprintVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DraftBlueprintVersionCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        var seed = request.CopyFromVersionId is { } seedId
            ? blueprint.FindVersion(seedId) ?? throw new NotFoundException("Blueprint Version", seedId)
            : null;

        var version = blueprint.DraftNewVersion(request.VersionTag, seed, request.Description, actorId);

        repository.Update(blueprint);
        return version.Id;
    }
}

/// <summary>Renames a draft. A published tag is what something pins to, and is never renamed.</summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RenameBlueprintDraftVersionCommand(
    Guid Id,
    Guid VersionId,
    string VersionTag,
    long? ExpectedConcurrencyToken = null) : ICommand<RenameBlueprintDraftVersionCommand>, IExpectsConcurrencyToken;

internal sealed class RenameBlueprintDraftVersionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameBlueprintDraftVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameBlueprintDraftVersionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.RenameDraftVersion(request.VersionId, request.VersionTag, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>What changed in a draft, in the author's words.</summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateBlueprintDraftNotesCommand(
    Guid Id,
    Guid VersionId,
    string? Description = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateBlueprintDraftNotesCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateBlueprintDraftNotesCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateBlueprintDraftNotesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateBlueprintDraftNotesCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.UpdateDraftNotes(request.VersionId, request.Description, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>The tool a draft is applied with, and which build of it. Null leaves it to the blueprint.</summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateBlueprintDraftToolCommand(
    Guid Id,
    Guid VersionId,
    ToolChoiceDto? Tool = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateBlueprintDraftToolCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateBlueprintDraftToolCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateBlueprintDraftToolCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateBlueprintDraftToolCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.UpdateDraftTool(request.VersionId, BlueprintHandlers.ToChoice(request.Tool), actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Sets what a draft's drift check does not count (ADR005): a chart's fields in its objects, or a module's attributes
/// in its resources. The whole list replaces the one the draft had. Refused for the other tool's rules, and for an
/// environment blueprint, whose levels are not checked for drift.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SetBlueprintDraftDriftIgnoresCommand(
    Guid Id,
    Guid VersionId,
    DriftIgnoresInput Ignores,
    long? ExpectedConcurrencyToken = null) : ICommand<SetBlueprintDraftDriftIgnoresCommand>, IExpectsConcurrencyToken;

/// <summary>
/// A draft's drift rules in its tool's terms. Send one list, the one its tool takes (<c>@oneOf</c> on the wire). An
/// empty list means the drift check leaves nothing out.
/// </summary>
/// <param name="Objects">
/// A chart's rules. Each names a kind of object, one object of that kind or all of them, and fields in it.
/// </param>
/// <param name="Resources">
/// A module's rules. Each names a resource type, one resource of that type or all of them, and attributes.
/// </param>
public sealed record DriftIgnoresInput(
    IReadOnlyList<ObjectDriftIgnoreInput>? Objects = null,
    IReadOnlyList<ResourceDriftIgnoreInput>? Resources = null);

/// <summary>Fields a chart's drift check does not count in one kind of object, or in one object.</summary>
/// <param name="Kind">The object's kind: <c>Deployment</c>.</param>
/// <param name="Name">One object of that kind, by name. Null means every object of that kind.</param>
/// <param name="Paths">Each field as a JSON pointer into the object: <c>/spec/replicas</c>.</param>
public sealed record ObjectDriftIgnoreInput(string Kind, string? Name, IReadOnlyList<string> Paths);

/// <summary>
/// Attributes a module's drift check does not count in every resource of one type, or in one resource.
/// </summary>
/// <param name="Type">The resource type: <c>aws_autoscaling_group</c>.</param>
/// <param name="Address">
/// One resource of that type, as the drift report names it. Null means every resource of that type.
/// </param>
/// <param name="Attributes">
/// Each attribute as <c>ignore_changes</c> names it: <c>desired_capacity</c>, <c>tags_all["team"]</c>.
/// </param>
public sealed record ResourceDriftIgnoreInput(string Type, string? Address, IReadOnlyList<string> Attributes);

internal sealed class SetBlueprintDraftDriftIgnoresCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetBlueprintDraftDriftIgnoresCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetBlueprintDraftDriftIgnoresCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        if (blueprint is not WorkloadBlueprint workload)
        {
            throw new OrchestratorDomainException(
                $"'{blueprint.Name}' is an environment blueprint, and only a component's or a resource's instance is "
                + "checked for drift.");
        }

        switch (request.Ignores)
        {
            case { Objects: { } objects, Resources: null }:
                workload.SetDraftDriftIgnores(
                    request.VersionId,
                    [.. objects.Select(ignore => new ObjectDriftIgnore(ignore.Kind, ignore.Name, ignore.Paths))],
                    actorId);
                break;

            case { Resources: { } resources, Objects: null }:
                workload.SetDraftDriftIgnores(
                    request.VersionId,
                    [.. resources.Select(ignore => new ResourceDriftIgnore(ignore.Type, ignore.Address, ignore.Attributes))],
                    actorId);
                break;

            default:
                throw new OrchestratorDomainException(
                    "Send one list of rules: objects for a version that installs a chart, resources for one that applies "
                    + "a module.");
        }

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Proposes a source for one level of a draft and asks for it to be checked. The draft's source changes only
/// once the check finds the artifact (ADR018).
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c>, or <c>Slot</c> for what each slot builds.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record ProposeBlueprintDraftSourceCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    BlueprintArtifactSourceInput Source,
    long? ExpectedConcurrencyToken = null) : ICommand<ProposeBlueprintDraftSourceCommand>, IExpectsConcurrencyToken;

internal sealed class ProposeBlueprintDraftSourceCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ProposeBlueprintDraftSourceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ProposeBlueprintDraftSourceCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.ProposeDraftSource(
            request.VersionId,
            BlueprintDrafts.ToLevel(request.Level),
            BlueprintArtifactSourceMapping.ToSource(request.Source),
            actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Saves a source without waiting for a check. It is for a source host that is down, not for an artifact that is
/// missing. Publishing still waits for a check that finds the artifact.
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SaveBlueprintDraftSourceUncheckedCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    BlueprintArtifactSourceInput Source,
    long? ExpectedConcurrencyToken = null) : ICommand<SaveBlueprintDraftSourceUncheckedCommand>, IExpectsConcurrencyToken;

internal sealed class SaveBlueprintDraftSourceUncheckedCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SaveBlueprintDraftSourceUncheckedCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        SaveBlueprintDraftSourceUncheckedCommand request,
        CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.SaveDraftSourceUnchecked(
            request.VersionId,
            BlueprintDrafts.ToLevel(request.Level),
            BlueprintArtifactSourceMapping.ToSource(request.Source),
            actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Records what a check of a draft's proposed source found. The source it checked is sent back, so an answer
/// about a coordinate the author has since replaced is recognised and dropped.
/// </summary>
/// <remarks>
/// The worker sends this, running as the platform. So it skips the ownership reach check, as the availability record
/// does. It is idempotent by state: a retried activity finds the candidate already promoted or replaced, and changes
/// nothing.
/// </remarks>
/// <param name="Status">
/// A <c>BlueprintVersionAvailability</c> value, such as <c>Available</c> or <c>NotFound</c>.
/// </param>
/// <param name="Step">The check step this answers.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordBlueprintDraftSourceCheckCommand(
    Guid Id,
    Guid VersionId,
    BlueprintArtifactSourceInput Source,
    string Status,
    string? Message = null,
    string? ResolvedDigest = null,
    WorkflowStepRef? Step = null) : ICommand<RecordBlueprintDraftSourceCheckCommand>;

internal sealed class RecordBlueprintDraftSourceCheckCommandHandler(
    IBlueprintRepository repository,
    ISourceInterfaceRepository observations,
    CheckStepResolver steps,
    ICurrentPrincipal principal)
    : IRequestHandler<RecordBlueprintDraftSourceCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordBlueprintDraftSourceCheckCommand request, CancellationToken cancellationToken)
    {
        var blueprint = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(BlueprintHandlers.EntityType, request.Id);

        var check = await steps.OpenAsync(
            request.Step, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, request.VersionId), cancellationToken);

        // Gone between the check and the answer — discarded, say. Nothing to record it on, and the step stays to say so.
        if (blueprint.FindVersion(request.VersionId) is null)
        {
            check?.MarkInactive("The version was discarded before its proposed source was fetched.", principal.PrincipalId);
            return blueprint.Id;
        }

        var status = RequestMapping.ToEnum<BlueprintVersionAvailability>(request.Status, "availability status");
        var version = blueprint.FindVersion(request.VersionId)!;
        var level = version.CandidateLevel;

        var promoted = blueprint.RecordDraftSourceCheck(
            request.VersionId,
            BlueprintArtifactSourceMapping.ToSource(request.Source),
            status,
            request.Message,
            request.ResolvedDigest,
            DateTimeOffset.UtcNow);
        check?.Complete(new FetchArtifactReport(status, request.Message, request.ResolvedDigest), principal.PrincipalId);

        // Found, the proposed source is the level's own, and is read as that — by the version's check where the whole
        // version was checked again, which asks for the reading of each level it finds.
        if (promoted && check is not null && !version.IsCheckPending)
            await SourceReadingRequester.RequestAsync(observations, version, level, principal.PrincipalId, cancellationToken);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// What an environment blueprint's draft builds beyond its foundation: whether each slot builds something (its
/// source arrives through a check), the tool the slot level is applied with, and the targets it generates.
/// </summary>
/// <param name="KeepSlotLevel">False drops the slot level, and with it its inputs and outputs.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateBlueprintDraftCompositionCommand(
    Guid Id,
    Guid VersionId,
    bool KeepSlotLevel,
    ToolChoiceDto? SlotTool = null,
    IReadOnlyList<TargetGenerationDto>? GeneratesTargets = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateBlueprintDraftCompositionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateBlueprintDraftCompositionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateBlueprintDraftCompositionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateBlueprintDraftCompositionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        EnvironmentBlueprint.Of(blueprint, BlueprintDrafts.BuildsAtSlots).UpdateDraftComposition(
            request.VersionId,
            request.KeepSlotLevel,
            BlueprintHandlers.ToChoice(request.SlotTool),
            [.. (request.GeneratesTargets ?? []).Select(BlueprintCompositions.ToGeneration)],
            actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

// ── Inputs ──

/// <summary>Adds an input to one level of a draft, after the inputs it already takes.</summary>
/// <param name="Level">
/// An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — that names the tool that takes it. Null for a
/// component's or a resource's blueprint, which has one tool.
/// </param>
/// <param name="Bindings">
/// Where it comes from: one binding at the empty path, or one per member. Each is a provider, an answer, or both.
/// </param>
/// <param name="Limits">
/// The limits the blueprint puts on it beyond its type (ADR014). Without limits, it takes every value the type takes.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record AddInputDefinitionCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    string Name,
    string? TypeSchema = null,
    bool Required = false,
    string? Description = null,
    string? DeclaredDefault = null,
    IReadOnlyList<InputBindingInput>? Bindings = null,
    long? ExpectedConcurrencyToken = null,
    IReadOnlyList<InputLimitInput>? Limits = null) : ICommand<AddInputDefinitionCommand>, IExpectsConcurrencyToken;

/// <summary>One limit as a client writes it (<see cref="InputLimit"/>).</summary>
/// <param name="Path">
/// Relative to the input: empty for the input itself, <c>cpu</c> for a member, or <c>[]</c> for a list's items.
/// </param>
/// <param name="Keyword">A <c>LimitKeyword</c>: <c>MaxLength</c>, <c>Minimum</c>, <c>Enum</c>…</param>
/// <param name="Value">The keyword's value as JSON: <c>20</c>, <c>["small","medium"]</c>.</param>
public sealed record InputLimitInput(string Path, string Keyword, string Value);

internal sealed class AddInputDefinitionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<AddInputDefinitionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddInputDefinitionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        var added = blueprint.AddDraftInput(
            request.VersionId,
            BlueprintDrafts.ToLevel(request.Level),
            BlueprintDrafts.ToInput(
                request.Name, request.TypeSchema, request.Required, request.Description, request.DeclaredDefault,
                request.Bindings, BlueprintDrafts.ToLimits(request.Limits)),
            actorId);

        BlueprintDrafts.EnsureAllowedValuesFit(added);
        await EnvironmentContractResolver.EnsureReadsFitAsync(
            repository, blueprint.FindVersion(request.VersionId)!, [added], cancellationToken);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>Replaces one whole input of a draft, at the place where it is listed. It stays at its level.</summary>
/// <param name="Level">An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — or null, as on add.</param>
/// <param name="InputName">The input to replace, by the name it has now.</param>
/// <param name="Name">Its name after the update. Send the same name to keep it.</param>
/// <param name="Limits">
/// The limits the blueprint puts on it (ADR014). When this is left out, the input keeps the limits it has that its
/// type still takes. So a client that does not edit limits, such as one that writes an answer in the row, never drops
/// them.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateInputDefinitionCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    string InputName,
    string Name,
    string? TypeSchema = null,
    bool Required = false,
    string? Description = null,
    string? DeclaredDefault = null,
    IReadOnlyList<InputBindingInput>? Bindings = null,
    long? ExpectedConcurrencyToken = null,
    IReadOnlyList<InputLimitInput>? Limits = null) : ICommand<UpdateInputDefinitionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateInputDefinitionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateInputDefinitionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateInputDefinitionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        var level = BlueprintDrafts.ToLevel(request.Level);

        // Left out, the limits it has stay, as many as its type still takes.
        var limits = request.Limits is { } written
            ? BlueprintDrafts.ToLimits(written)
            : blueprint.FindVersion(request.VersionId)?.FindInput(level, request.InputName) is { } current
                ? InputLimits.KeptFor(request.Name.Trim(), request.TypeSchema, current.Limits)
                : null;

        var version = blueprint.UpdateDraftInput(
            request.VersionId,
            level,
            request.InputName,
            BlueprintDrafts.ToInput(
                request.Name, request.TypeSchema, request.Required, request.Description, request.DeclaredDefault,
                request.Bindings, limits),
            actorId);

        var updated = version.FindInput(level, request.Name)!;
        BlueprintDrafts.EnsureAllowedValuesFit(updated);
        await EnvironmentContractResolver.EnsureReadsFitAsync(repository, version, [updated], cancellationToken);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Removes inputs from one level of a draft: all of them, or none if one name matches no input. After that, the
/// module answers each with its own default.
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — or null, as on add.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RemoveInputDefinitionsCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    IReadOnlyList<string> InputNames,
    long? ExpectedConcurrencyToken = null) : ICommand<RemoveInputDefinitionsCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveInputDefinitionsCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveInputDefinitionsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveInputDefinitionsCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.RemoveDraftInputs(request.VersionId, BlueprintDrafts.ToLevel(request.Level), request.InputNames, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

// ── Outputs ──

/// <summary>Adds an output to one level of a draft, after the outputs it already returns.</summary>
/// <param name="Level">
/// An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — that names the tool that returns it. Null for a
/// component's or a resource's blueprint, which has one tool.
/// </param>
/// <param name="Source">
/// Where it comes from. A chart's output is read after the apply, a module's output is its own, and an environment
/// blueprint's output may be left to each environment version. Null for an output the tool publishes itself, which is
/// not sensitive.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record AddOutputDefinitionCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    string Name,
    string? TypeSchema = null,
    string? Description = null,
    OutputSourceInput? Source = null,
    long? ExpectedConcurrencyToken = null) : ICommand<AddOutputDefinitionCommand>, IExpectsConcurrencyToken;

internal sealed class AddOutputDefinitionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<AddOutputDefinitionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddOutputDefinitionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.AddDraftOutput(
            request.VersionId,
            BlueprintDrafts.ToLevel(request.Level),
            BlueprintDrafts.ToOutput(request.Name, request.TypeSchema, request.Description, request.Source),
            actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>Replaces one whole output of a draft, at the place where it is listed. It stays at its level.</summary>
/// <param name="Level">An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — or null, as on add.</param>
/// <param name="OutputName">The output to replace, by the name it has now.</param>
/// <param name="Name">Its name after the update. Send the same name to keep it.</param>
/// <param name="Source">Where it comes from, as on add.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record UpdateOutputDefinitionCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    string OutputName,
    string Name,
    string? TypeSchema = null,
    string? Description = null,
    OutputSourceInput? Source = null,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateOutputDefinitionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateOutputDefinitionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateOutputDefinitionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateOutputDefinitionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.UpdateDraftOutput(
            request.VersionId,
            BlueprintDrafts.ToLevel(request.Level),
            request.OutputName,
            BlueprintDrafts.ToOutput(request.Name, request.TypeSchema, request.Description, request.Source),
            actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>Removes one output from one level of a draft.</summary>
/// <param name="Level">An <c>EnvironmentLevel</c> — <c>Foundation</c> or <c>Slot</c> — or null, as on add.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RemoveOutputDefinitionCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    string OutputName,
    long? ExpectedConcurrencyToken = null)
    : ICommand<RemoveOutputDefinitionCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveOutputDefinitionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveOutputDefinitionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveOutputDefinitionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        blueprint.RemoveDraftOutput(request.VersionId, BlueprintDrafts.ToLevel(request.Level), request.OutputName, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

// ── Environment contracts (ADR014) ──

/// <summary>
/// Names the environment blueprints a component or resource draft is designed against. It replaces the whole set. An
/// empty set leaves its <c>environment.outputs.*</c> open and lets it be placed in any environment.
/// </summary>
/// <remarks>
/// Refused when the draft already reads a name that not every blueprint in the new set publishes. So the set and the
/// reads never disagree on a saved draft.
/// </remarks>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SetBlueprintDraftRunsOnCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<Guid> RunsOn,
    long? ExpectedConcurrencyToken = null) : ICommand<SetBlueprintDraftRunsOnCommand>, IExpectsConcurrencyToken;

internal sealed class SetBlueprintDraftRunsOnCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetBlueprintDraftRunsOnCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetBlueprintDraftRunsOnCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        await EnvironmentContractResolver.EnsureEnvironmentBlueprintsAsync(
            repository, request.RunsOn, cancellationToken);

        var version = WorkloadBlueprint.Of(blueprint).SetDraftRunsOn(request.VersionId, request.RunsOn, actorId);

        await EnvironmentContractResolver.EnsureReadsFitAsync(
            repository, version, version.EveryInput.Select(at => at.Input), cancellationToken);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Records what an environment blueprint draft answers for an output name it no longer publishes, so readers
/// published before the rename keep resolving.
/// </summary>
/// <param name="Fallback">
/// <c>outputs.&lt;name&gt;</c> for another output the version publishes, or a JSON literal.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SetOutputFallbackCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    string Fallback,
    long? ExpectedConcurrencyToken = null) : ICommand<SetOutputFallbackCommand>, IExpectsConcurrencyToken;

internal sealed class SetOutputFallbackCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetOutputFallbackCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetOutputFallbackCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        EnvironmentBlueprint.Of(blueprint, BlueprintDrafts.FallsBack).SetDraftOutputFallback(request.VersionId, request.Name, request.Fallback, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Removes a fallback. Once environments pin a version without it, the readers of the old name are refused there.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RemoveOutputFallbackCommand(Guid Id, Guid VersionId, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RemoveOutputFallbackCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveOutputFallbackCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveOutputFallbackCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveOutputFallbackCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        EnvironmentBlueprint.Of(blueprint, BlueprintDrafts.FallsBack).RemoveDraftOutputFallback(request.VersionId, request.Name, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Requires a dimension of every slot that an environment built from an environment blueprint draft has, or rewords
/// one already required. Then the version and everything running on it may read the dimension as
/// <c>environment.slot.dimensions.&lt;name&gt;</c>.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record SetBlueprintDraftDimensionCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    string? Description = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetBlueprintDraftDimensionCommand>, IExpectsConcurrencyToken;

internal sealed class SetBlueprintDraftDimensionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetBlueprintDraftDimensionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetBlueprintDraftDimensionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        EnvironmentBlueprint.Of(blueprint, BlueprintDrafts.RequiresDimensions).SetDraftDimension(request.VersionId, request.Name, request.Description, actorId);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// Stops requiring a dimension of every slot. Refused while the draft's slot level reads it. A generated target that
/// reads it is refused at publish, with the rest of the generation.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record RemoveBlueprintDraftDimensionCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    long? ExpectedConcurrencyToken = null) : ICommand<RemoveBlueprintDraftDimensionCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveBlueprintDraftDimensionCommandHandler(
    IBlueprintRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveBlueprintDraftDimensionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveBlueprintDraftDimensionCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);

        var version = EnvironmentBlueprint.Of(blueprint, BlueprintDrafts.RequiresDimensions).RemoveDraftDimension(request.VersionId, request.Name, actorId);

        await EnvironmentContractResolver.EnsureReadsFitAsync(
            repository, version, version.EveryInput.Select(at => at.Input), cancellationToken);

        repository.Update(blueprint);
        return blueprint.Id;
    }
}

/// <summary>
/// What every draft command shares: loading within reach, and turning the wire's strings into the model.
/// </summary>
internal static class BlueprintDrafts
{
    // What only an environment blueprint does, as a refusal to a draft of another type finishes it.

    public const string BuildsAtSlots =
        "builds a slot level at each slot, or generates execution targets: a target is a place work is deployed "
        + "into, which an environment is. Read what this builds through a dependency output instead";

    public const string FallsBack =
        "keeps its readers resolving across a rename with output fallbacks; a dependency's readers name the output they read";

    public const string RequiresDimensions = "requires dimensions of its slots; what runs on one reads them";

    /// <remarks>
    /// NotFound rather than a domain refusal for a version id that names nothing. A caller that refers to something
    /// that is not there gets a different answer from a refusal.
    /// </remarks>
    public static async ValueTask<(Blueprint Blueprint, Guid ActorId)> LoadAsync(
        IBlueprintRepository repository,
        ICurrentPrincipal principal,
        IOwnershipGuard ownership,
        Guid id,
        Guid versionId,
        CancellationToken ct)
    {
        var actorId = principal.RequirePrincipalId();
        var blueprint = await BlueprintHandlers.LoadAsync(repository, ownership, id, ct);

        if (blueprint.FindVersion(versionId) is null)
            throw new NotFoundException("Blueprint Version", versionId);

        return (blueprint, actorId);
    }

    /// <summary>The level a request names. Null for a workload's version, which has no level.</summary>
    public static EnvironmentLevel? ToLevel(string? level) =>
        string.IsNullOrWhiteSpace(level) ? null : RequestMapping.ToEnum<EnvironmentLevel>(level, "level");

    public static InputProvider? ToProvider(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? null : RequestMapping.ToEnum<InputProvider>(provider, "provider");

    public static InputDeclaration ToInput(
        string name,
        string? typeSchema,
        bool required,
        string? description,
        string? declaredDefault,
        IReadOnlyList<InputBindingInput>? bindings,
        IReadOnlyList<InputLimit>? limits = null) =>
        new(name, typeSchema, required, description, declaredDefault, [.. (bindings ?? []).Select(ToBinding)], limits);

    /// <summary>
    /// The limits a client wrote, with their keywords parsed. A parse error names the accepted keywords.
    /// </summary>
    public static IReadOnlyList<InputLimit>? ToLimits(IReadOnlyList<InputLimitInput>? limits) =>
        limits is null
            ? null
            : [.. limits.Select(limit => new InputLimit(limit.Path, RequestMapping.ToEnum<LimitKeyword>(limit.Keyword, "limit"), limit.Value))];

    /// <summary>
    /// Checks that every value a limit allows is one the input's type takes. The JSON Schema validator answers this,
    /// and the domain does not depend on that validator. The limits on a list's items are left to the value check,
    /// which holds a value to both the type and the limits.
    /// </summary>
    public static void EnsureAllowedValuesFit(InputDefinition input)
    {
        foreach (var limit in input.Limits.Where(limit => limit.Keyword == LimitKeyword.Enum && !limit.Path.Contains("[]", StringComparison.Ordinal)))
        {
            var at = limit.Path.Length == 0 ? input.Name : $"{input.Name}.{limit.Path}";

            foreach (var value in System.Text.Json.Nodes.JsonNode.Parse(limit.Value) as System.Text.Json.Nodes.JsonArray ?? [])
            {
                var json = value?.ToJsonString() ?? "null";

                if (InputTypeCheck.Explain(input.Name, input.TypeSchema, at, json) is { } mismatch)
                    throw new OrchestratorDomainException($"'{at}' allows {json}, which its type does not take: {mismatch}");
            }
        }
    }

    public static OutputDeclaration ToOutput(string name, string? typeSchema, string? description, OutputSourceInput? source) =>
        new(name, typeSchema, description, OutputSourceMapping.ToSource(name, source));

    /// <summary>A provider, an answer, or both. A binding that has neither is refused here.</summary>
    private static InputBinding ToBinding(InputBindingInput binding)
    {
        var path = binding.Path?.Trim() ?? string.Empty;
        var provider = ToProvider(binding.Provider);

        if (binding.Expression is null && provider is null)
        {
            throw new OrchestratorDomainException(
                $"'{(path.Length == 0 ? "the value" : path)}' takes a provider, an answer, or both — neither was given.");
        }

        return binding.Expression is { } expression
            ? ValueExpressionMapping.ToAnsweredBinding(path, expression).WithProvider(provider)
            : InputBinding.Supplied(path, provider!.Value);
    }
}
