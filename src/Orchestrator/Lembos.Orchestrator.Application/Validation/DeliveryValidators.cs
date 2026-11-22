using FluentValidation;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Validation;

public sealed class CreateEnvironmentCommandValidator : AbstractValidator<CreateEnvironmentCommand>
{
    public CreateEnvironmentCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Type).NotEmpty();
        RuleFor(command => command.Stage).NotEmpty();
    }
}

public sealed class RenameEnvironmentCommandValidator : AbstractValidator<RenameEnvironmentCommand>
{
    public RenameEnvironmentCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ListEnvironmentsQueryValidator : AbstractValidator<ListEnvironmentsQuery>
{
    public ListEnvironmentsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateInstanceSpecCommandValidator : AbstractValidator<CreateInstanceSpecCommand>
{
    public CreateInstanceSpecCommandValidator()
    {
        RuleFor(command => command.SubjectId).RequiredId();
        RuleFor(command => command.OwnerId).RequiredId();
    }
}

internal static class InstanceSpecVersionRules
{
    internal static void Apply<T>(
        AbstractValidator<T> validator,
        Func<T, Guid> id,
        Func<T, string> versionTag,
        Func<T, Guid> blueprintVersionId,
        Func<T, IReadOnlyList<InputValueInput>?> inputValues)
    {
        validator.RuleFor(command => id(command)).RequiredId().WithName("Id");
        validator.RuleFor(command => versionTag(command)).NotEmpty().MaximumLength(64).WithName("VersionTag");
        validator.RuleFor(command => blueprintVersionId(command))
            .RequiredId().WithName("BlueprintVersionId");
        ApplyValueRules(validator, inputValues);
    }

    /// <summary>
    /// The shape rules for input values, wherever they are written: a version's own values and an environment's
    /// overrides.
    /// </summary>
    /// <remarks>
    /// These are the shape rules only. The domain and the blueprint decide which case a value is, whether its reference
    /// resolves, and whether the spec side may fill that property at all. Implementing them again here would give two
    /// rules to keep in agreement, and the copy in the validator would be the one that drifted.
    /// </remarks>
    internal static void ApplyValueRules<T>(
        AbstractValidator<T> validator,
        Func<T, IReadOnlyList<InputValueInput>?> inputValues) =>
        validator.RuleForEach(command => inputValues(command))
            .ChildRules(value =>
            {
                value.RuleFor(item => item.Name).NotEmpty().MaximumLength(256);
                value.RuleFor(item => item.Expression).NotNull();
                value.RuleFor(item => item.Expression.Template!).MaximumLength(2000)
                    .When(item => item.Expression?.Template is not null);
                value.RuleFor(item => item.Expression.Reference!.Dependency!.Output).NotEmpty().MaximumLength(512)
                    .When(item => item.Expression?.Reference?.Dependency is not null);
                value.RuleFor(item => item.Expression.Reference!.Context!).MaximumLength(512)
                    .When(item => item.Expression?.Reference?.Context is not null);
                value.RuleFor(item => item.Expression.Reference!.EnvironmentOutput!).MaximumLength(512)
                    .When(item => item.Expression?.Reference?.EnvironmentOutput is not null);
            })
            .WithName("InputValues");

    /// <summary>A command or query about one version of one spec.</summary>
    internal static void SpecDraftRules<T>(this AbstractValidator<T> validator, Func<T, Guid> id, Func<T, Guid> versionId)
    {
        validator.RuleFor(command => id(command)).RequiredId().WithName("Id");
        validator.RuleFor(command => versionId(command)).RequiredId().WithName("VersionId");
    }
}

public sealed class PublishInstanceSpecVersionCommandValidator
    : AbstractValidator<PublishInstanceSpecVersionCommand>
{
    public PublishInstanceSpecVersionCommandValidator() =>
        InstanceSpecVersionRules.Apply(this,
            command => command.Id, command => command.VersionTag, command => command.BlueprintVersionId,
            command => command.InputValues);
}

public sealed class StartInstanceSpecDraftCommandValidator : AbstractValidator<StartInstanceSpecDraftCommand>
{
    public StartInstanceSpecDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        RuleFor(command => command.BlueprintVersionId).RequiredId();
        RuleFor(command => command.CopyFromVersionId!.Value).RequiredId().When(command => command.CopyFromVersionId is not null);
    }
}

public sealed class SetInstanceSpecDraftBlueprintCommandValidator
    : AbstractValidator<SetInstanceSpecDraftBlueprintCommand>
{
    public SetInstanceSpecDraftBlueprintCommandValidator()
    {
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
        RuleFor(command => command.BlueprintVersionId).RequiredId();
    }
}

public sealed class SetInstanceSpecDraftDeliveryCommandValidator : AbstractValidator<SetInstanceSpecDraftDeliveryCommand>
{
    public SetInstanceSpecDraftDeliveryCommandValidator()
    {
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
        RuleForEach(command => command.Placement).ChildRules(entry =>
        {
            entry.RuleFor(item => item.EnvironmentId).RequiredId();
            entry.RuleFor(item => item.SlotNames).NotEmpty();
        });
    }
}

public sealed class SetInstanceSpecDraftInputsCommandValidator : AbstractValidator<SetInstanceSpecDraftInputsCommand>
{
    public SetInstanceSpecDraftInputsCommandValidator()
    {
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
        InstanceSpecVersionRules.ApplyValueRules(this, command => command.InputValues);
        RuleForEach(command => command.Overrides).ChildRules(entry =>
        {
            entry.RuleFor(item => item.EnvironmentId).RequiredId();
            InstanceSpecVersionRules.ApplyValueRules(entry, item => item.InputValues);
            entry.RuleForEach(item => item.Rules).ChildRules(MergeRuleShape);
        });
        RuleForEach(command => command.SlotOverrides).ChildRules(entry =>
        {
            entry.RuleFor(item => item.EnvironmentId).RequiredId();
            entry.RuleFor(item => item.SlotName).NotEmpty().MaximumLength(64);
            InstanceSpecVersionRules.ApplyValueRules(entry, item => item.InputValues);
            entry.RuleForEach(item => item.Rules).ChildRules(MergeRuleShape);
        });
    }

    private static void MergeRuleShape(InlineValidator<InputMergeRuleInput> rule)
    {
        rule.RuleFor(item => item.InputName).NotEmpty().MaximumLength(256);
        rule.RuleFor(item => item.Mode).NotEmpty();
        rule.RuleFor(item => item.Key).MaximumLength(256);
    }
}

public sealed class SetInstanceSpecDraftRetentionCommandValidator
    : AbstractValidator<SetInstanceSpecDraftRetentionCommand>
{
    public SetInstanceSpecDraftRetentionCommandValidator() =>
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
}

public sealed class SetInstanceSpecDraftNotesCommandValidator : AbstractValidator<SetInstanceSpecDraftNotesCommand>
{
    public SetInstanceSpecDraftNotesCommandValidator()
    {
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

public sealed class RenameInstanceSpecDraftCommandValidator : AbstractValidator<RenameInstanceSpecDraftCommand>
{
    public RenameInstanceSpecDraftCommandValidator()
    {
        this.SpecDraftRules(command => command.Id, command => command.VersionId);
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class GetInstanceSpecVersionValuesQueryValidator : AbstractValidator<GetInstanceSpecVersionValuesQuery>
{
    public GetInstanceSpecVersionValuesQueryValidator()
    {
        this.SpecDraftRules(query => query.Id, query => query.VersionId);
        RuleFor(query => query.EnvironmentId).RequiredId();
        RuleFor(query => query.SlotName).MaximumLength(64);
    }
}

public sealed class GetInstanceSpecVersionReadinessQueryValidator
    : AbstractValidator<GetInstanceSpecVersionReadinessQuery>
{
    public GetInstanceSpecVersionReadinessQueryValidator() =>
        this.SpecDraftRules(query => query.Id, query => query.VersionId);
}

public sealed class GetInstanceSpecVersionDeparturesQueryValidator
    : AbstractValidator<GetInstanceSpecVersionDeparturesQuery>
{
    public GetInstanceSpecVersionDeparturesQueryValidator() =>
        this.SpecDraftRules(query => query.Id, query => query.VersionId);
}

public sealed class DiscardInstanceSpecDraftVersionCommandValidator
    : AbstractValidator<DiscardInstanceSpecDraftVersionCommand>
{
    public DiscardInstanceSpecDraftVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        // No reason, and that is the difference from withdrawing: nothing can have pinned a draft, so
        // there is nobody to explain its removal to.
    }
}

public sealed class DiscardEnvironmentDraftVersionCommandValidator
    : AbstractValidator<DiscardEnvironmentDraftVersionCommand>
{
    public DiscardEnvironmentDraftVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

// ── An environment draft, section by section ──

public sealed class StartEnvironmentDraftCommandValidator : AbstractValidator<StartEnvironmentDraftCommand>
{
    public StartEnvironmentDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        RuleFor(command => command.BlueprintVersionId).RequiredId();
        RuleFor(command => command.TargetId).RequiredId();
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

public sealed class RenameEnvironmentDraftCommandValidator : AbstractValidator<RenameEnvironmentDraftCommand>
{
    public RenameEnvironmentDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class SetEnvironmentDraftNotesCommandValidator : AbstractValidator<SetEnvironmentDraftNotesCommand>
{
    public SetEnvironmentDraftNotesCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

public sealed class SetEnvironmentDraftBlueprintVersionCommandValidator
    : AbstractValidator<SetEnvironmentDraftBlueprintVersionCommand>
{
    public SetEnvironmentDraftBlueprintVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.BlueprintVersionId).RequiredId();
    }
}

public sealed class SetEnvironmentDraftHostingCommandValidator : AbstractValidator<SetEnvironmentDraftHostingCommand>
{
    public SetEnvironmentDraftHostingCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

public sealed class SetEnvironmentDraftTargetCommandValidator : AbstractValidator<SetEnvironmentDraftTargetCommand>
{
    public SetEnvironmentDraftTargetCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Target).NotNull();
        RuleFor(command => command.Target.TargetId).RequiredId().When(command => command.Target is not null);
        RuleFor(command => command.Target.Alias).MaximumLength(64).When(command => command.Target is not null);
        RuleFor(command => command.Target.Region).MaximumLength(64).When(command => command.Target is not null);
        RuleFor(command => command.Replacing).MaximumLength(80);
    }
}

public sealed class RemoveEnvironmentDraftTargetCommandValidator : AbstractValidator<RemoveEnvironmentDraftTargetCommand>
{
    public RemoveEnvironmentDraftTargetCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Key).NotEmpty().MaximumLength(80);
    }
}

public sealed class SetEnvironmentDraftSlotCommandValidator : AbstractValidator<SetEnvironmentDraftSlotCommand>
{
    public SetEnvironmentDraftSlotCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Slot).NotNull();
        RuleFor(command => command.Slot.Name).NotEmpty().MaximumLength(63).When(command => command.Slot is not null);
    }
}

public sealed class SetEnvironmentDraftOutputCommandValidator : AbstractValidator<SetEnvironmentDraftOutputCommand>
{
    public SetEnvironmentDraftOutputCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Output).NotNull();
        RuleFor(command => command.Output.Name).NotEmpty().MaximumLength(256).When(command => command.Output is not null);
    }
}

public sealed class SetEnvironmentDraftSlotOrderCommandValidator : AbstractValidator<SetEnvironmentDraftSlotOrderCommand>
{
    public SetEnvironmentDraftSlotOrderCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Order).NotNull();
        RuleForEach(command => command.Order).ChildRules(slot =>
        {
            slot.RuleFor(item => item.SlotName).NotEmpty().MaximumLength(64);
            slot.RuleFor(item => item.DependsOn).NotNull();
            slot.RuleForEach(item => item.DependsOn).NotEmpty().MaximumLength(64);
        });
    }
}

public sealed class SetEnvironmentDraftInputCommandValidator : AbstractValidator<SetEnvironmentDraftInputCommand>
{
    public SetEnvironmentDraftInputCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.InputName).NotEmpty().MaximumLength(256);
        InstanceSpecVersionRules.ApplyValueRules(this, command => command.Values);
    }
}

public sealed class SetEnvironmentDraftInputValueCommandValidator : AbstractValidator<SetEnvironmentDraftInputValueCommand>
{
    public SetEnvironmentDraftInputValueCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Value).NotNull();
        RuleFor(command => command.Value.Name).NotEmpty().MaximumLength(256).When(command => command.Value is not null);
    }
}

/// <summary>Shared by cordoning, uncordoning and draining: each names an environment and one of its slots.</summary>
internal static class SlotStateRules
{
    internal static void Apply<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, Guid>> id,
        System.Linq.Expressions.Expression<Func<T, string>> slotName)
    {
        validator.RuleFor(id).RequiredId();
        validator.RuleFor(slotName).NotEmpty().MaximumLength(63);
    }
}

public sealed class CordonSlotCommandValidator : AbstractValidator<CordonSlotCommand>
{
    public CordonSlotCommandValidator()
    {
        SlotStateRules.Apply(this, command => command.Id, command => command.SlotName);
        RuleFor(command => command.Reason).MaximumLength(SlotInstance.MaxStateReasonLength);
    }
}

public sealed class UncordonSlotCommandValidator : AbstractValidator<UncordonSlotCommand>
{
    public UncordonSlotCommandValidator() =>
        SlotStateRules.Apply(this, command => command.Id, command => command.SlotName);
}

public sealed class DrainSlotCommandValidator : AbstractValidator<DrainSlotCommand>
{
    public DrainSlotCommandValidator()
    {
        SlotStateRules.Apply(this, command => command.Id, command => command.SlotName);
        RuleFor(command => command.Reason).MaximumLength(SlotInstance.MaxStateReasonLength);
    }
}

public sealed class GetSlotDrainPlanQueryValidator : AbstractValidator<GetSlotDrainPlanQuery>
{
    public GetSlotDrainPlanQueryValidator()
    {
        RuleFor(query => query.EnvironmentId).RequiredId();
        RuleFor(query => query.SlotName).NotEmpty().MaximumLength(63);
    }
}

internal static class DesiredStateRules
{
    internal static void Apply<T>(AbstractValidator<T> validator, Func<T, DesiredStateDto> desired)
    {
        // A blueprint version is what actually builds the thing, so desired state without one describes
        // nothing that could be deployed.
        validator.RuleFor(command => desired(command).BlueprintVersionId)
            .RequiredId().When(command => desired(command) is not null).WithName("Desired.BlueprintVersionId");
        // The resolved values are checked for being JSON at all, and for nothing else: which of them
        // are permissible is the blueprint's schema to say, and it is checked against that where the
        // resolution happens rather than guessed at here.
        validator.RuleFor(command => desired(command).InputsJson)
            .Must(ResolvedInputRules.BeJsonOrAbsent)
            .When(command => desired(command) is not null)
            .WithName("Desired.InputsJson")
            .WithMessage("Resolved inputs must be JSON.");
    }
}

internal static class ResolvedInputRules
{
    /// <summary>Absent is legal — nothing resolved yet, or nothing observed yet.</summary>
    internal static bool BeJsonOrAbsent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return true;

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(json);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

public sealed class RecordWorkloadInstanceHealthCommandValidator : AbstractValidator<RecordWorkloadInstanceHealthCommand>
{
    public RecordWorkloadInstanceHealthCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Health).NotEmpty();
    }
}

public sealed class ListWorkloadInstancesQueryValidator : AbstractValidator<ListWorkloadInstancesQuery>
{
    public ListWorkloadInstancesQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

// ── Requests ──

public sealed class RollBackToDeploymentCommandValidator : AbstractValidator<RollBackToDeploymentCommand>
{
    public RollBackToDeploymentCommandValidator()
    {
        RuleFor(command => command.InstanceId).RequiredId();
        RuleFor(command => command.MadeById).RequiredId();
    }
}

public sealed class TearDownEnvironmentCommandValidator : AbstractValidator<TearDownEnvironmentCommand>
{
    public TearDownEnvironmentCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(TeardownWorkflow.MaxReasonLength);
    }
}

public sealed class TearDownWorkloadInstanceCommandValidator : AbstractValidator<TearDownWorkloadInstanceCommand>
{
    public TearDownWorkloadInstanceCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(TeardownWorkflow.MaxReasonLength);
    }
}

public sealed class KeepPlacementCommandValidator : AbstractValidator<KeepPlacementCommand>
{
    public KeepPlacementCommandValidator()
    {
        RuleFor(command => command.SubjectType)
            .Must(type => type is { } value
                          && (value.Equals("Component", StringComparison.OrdinalIgnoreCase)
                              || value.Equals("Resource", StringComparison.OrdinalIgnoreCase)))
            .WithMessage("'Subject Type' must be Component or Resource.");
        RuleFor(command => command.SubjectId).RequiredId();
        RuleFor(command => command.EnvironmentId).RequiredId();
        RuleFor(command => command.SlotName).NotEmpty().MaximumLength(63);
    }
}

// ── Release ──

public sealed class AbandonReleaseCommandValidator : AbstractValidator<AbandonReleaseCommand>
{
    public AbandonReleaseCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}
