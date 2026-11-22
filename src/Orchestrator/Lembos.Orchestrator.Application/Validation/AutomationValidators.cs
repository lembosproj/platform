using FluentValidation;
using Lembos.Core.Automation;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

namespace Lembos.Orchestrator.Application.Validation;

public sealed class AddGroupWebhookCommandValidator : AbstractValidator<AddGroupWebhookCommand>
{
    public AddGroupWebhookCommandValidator()
    {
        RuleFor(command => command.GroupId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(Webhook.NameMaxLength);
        RuleFor(command => command.Url).NotEmpty().MaximumLength(Webhook.UrlMaxLength);
        RuleFor(command => command.EventTypes).NotEmpty().WithMessage("Choose at least one type of event to send it.");
        this.NarrowingRules(command => command.EnvironmentIds, command => command.SubjectIds);
    }
}

public sealed class UpdateGroupWebhookCommandValidator : AbstractValidator<UpdateGroupWebhookCommand>
{
    public UpdateGroupWebhookCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(Webhook.NameMaxLength);
        RuleFor(command => command.Url).NotEmpty().MaximumLength(Webhook.UrlMaxLength);
        RuleFor(command => command.EventTypes).NotEmpty().WithMessage("Choose at least one type of event to send it.");
        this.NarrowingRules(command => command.EnvironmentIds, command => command.SubjectIds);
    }
}

internal static class WebhookValidation
{
    private static readonly IReadOnlyList<Guid> NoEnvironments = [];
    private static readonly IReadOnlyList<WebhookSubjectDto> NoSubjects = [];

    /// <summary>
    /// The shape rules for what a webhook is narrowed to: ids that name something, and no more of them than the webhook
    /// may keep.
    /// </summary>
    public static void NarrowingRules<T>(
        this AbstractValidator<T> validator,
        Func<T, IReadOnlyList<Guid>?> environmentIds,
        Func<T, IReadOnlyList<WebhookSubjectDto>?> subjectIds)
    {
        validator.RuleFor(command => (environmentIds(command) ?? NoEnvironments).Count)
            .LessThanOrEqualTo(Webhook.NarrowedToMaxCount)
            .WithName("EnvironmentIds")
            .WithMessage($"Narrow it to at most {Webhook.NarrowedToMaxCount} environments.");
        validator.RuleForEach(command => environmentIds(command) ?? NoEnvironments).RequiredId().WithName("EnvironmentIds");

        validator.RuleFor(command => (subjectIds(command) ?? NoSubjects).Count)
            .LessThanOrEqualTo(Webhook.NarrowedToMaxCount)
            .WithName("SubjectIds")
            .WithMessage($"Narrow it to at most {Webhook.NarrowedToMaxCount} components and resources.");
        validator.RuleForEach(command => subjectIds(command) ?? NoSubjects)
            .ChildRules(subject =>
            {
                subject.RuleFor(item => item.Type).NotEmpty();
                subject.RuleFor(item => item.Id).RequiredId();
            })
            .WithName("SubjectIds");
    }
}

public sealed class ListWebhooksForEntityQueryValidator : AbstractValidator<ListWebhooksForEntityQuery>
{
    public ListWebhooksForEntityQueryValidator()
    {
        RuleFor(query => query.EntityType).NotEmpty();
        RuleFor(query => query.EntityId).RequiredId();
    }
}

public sealed class ListWebhookCoveredGroupsQueryValidator : AbstractValidator<ListWebhookCoveredGroupsQuery>
{
    public ListWebhookCoveredGroupsQueryValidator() => RuleFor(query => query.GroupId).RequiredId();
}

public sealed class ListWebhookDeliveriesQueryValidator : AbstractValidator<ListWebhookDeliveriesQuery>
{
    public ListWebhookDeliveriesQueryValidator()
    {
        RuleFor(query => query.WebhookId).RequiredId();
        this.PagingRules(query => query.Page, query => query.PageSize);
    }
}

public sealed class RecordWebhookDeliveryCommandValidator : AbstractValidator<RecordWebhookDeliveryCommand>
{
    public RecordWebhookDeliveryCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Outcome).NotEmpty();
        RuleFor(command => command.StatusCode).InclusiveBetween(100, 599);
    }
}

public sealed class ConnectWebhookCommandValidator : AbstractValidator<ConnectWebhookCommand>
{
    public ConnectWebhookCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Url).NotEmpty();
    }
}

public sealed class RecordWebhookVerificationFailureCommandValidator : AbstractValidator<RecordWebhookVerificationFailureCommand>
{
    public RecordWebhookVerificationFailureCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Url).NotEmpty();
        RuleFor(command => command.Reason).NotEmpty();
    }
}

public sealed class PublishWebhookEventsCommandValidator : AbstractValidator<PublishWebhookEventsCommand>
{
    public PublishWebhookEventsCommandValidator() => RuleFor(command => command.Events).NotEmpty();
}

public sealed class RemoveWebhookDeliveriesPastRetentionCommandValidator
    : AbstractValidator<RemoveWebhookDeliveriesPastRetentionCommand>
{
    public RemoveWebhookDeliveriesPastRetentionCommandValidator()
    {
        RuleFor(command => command.DeliveryIds)
            .NotEmpty()
            .Must(ids => ids.Count <= ListWebhookDeliveriesPastRetentionQuery.MaxBatch)
            .WithMessage($"Remove at most {ListWebhookDeliveriesPastRetentionQuery.MaxBatch} at a time.");
        RuleForEach(command => command.DeliveryIds).RequiredId();
    }
}

// ── Previews ──

public sealed class PreviewDraftVersionCommandValidator : AbstractValidator<PreviewDraftVersionCommand>
{
    public PreviewDraftVersionCommandValidator()
    {
        RuleFor(command => command.EnvironmentId).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

// ── Step transcripts and the execution log ──

public sealed class AppendExecutionLogCommandValidator : AbstractValidator<AppendExecutionLogCommand>
{
    /// <summary>
    /// The most one chunk may carry.
    /// </summary>
    /// <remarks>
    /// It is far above what a relay sends, because a relay batches forty lines. It is far below what would make one row
    /// a problem. A line of a plan's JSON can be long, but a chunk of megabytes means a sender that stopped batching.
    /// </remarks>
    public const int MaxText = 1024 * 1024;

    public AppendExecutionLogCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.StepId).RequiredId();
        RuleFor(command => command.Attempt).GreaterThanOrEqualTo(1);
        RuleFor(command => command.Sequence).GreaterThanOrEqualTo(1);
        RuleFor(command => command.Text).NotNull().MaximumLength(MaxText);
    }
}

public sealed class GetStepTranscriptQueryValidator : AbstractValidator<GetStepTranscriptQuery>
{
    public GetStepTranscriptQueryValidator()
    {
        RuleFor(query => query.StepId).RequiredId();
        RuleFor(query => query.Offset).GreaterThanOrEqualTo(0);
        RuleFor(query => query.Length).InclusiveBetween(1, GetStepTranscriptQuery.MaxLength);
    }
}

public sealed class RecordPlanCommandValidator : AbstractValidator<RecordPlanCommand>
{
    public RecordPlanCommandValidator() => this.PlannedChangeRules(command => command.Changes, command => command.Omitted);
}

public sealed class RecordDiffCommandValidator : AbstractValidator<RecordDiffCommand>
{
    public RecordDiffCommandValidator() => this.PlannedChangeRules(command => command.Changes, command => command.Omitted);
}

public sealed class RecordApplyCommandValidator : AbstractValidator<RecordApplyCommand>
{
    public RecordApplyCommandValidator()
    {
        RuleFor(command => command.Changes)
            .Must(listed => listed is null || listed.Count <= PlannedChangeList.MaxListed)
            .WithMessage($"An apply names at most {PlannedChangeList.MaxListed} changes; count the rest as omitted.")
            .Must(listed => listed is null || listed.All(change => !string.IsNullOrWhiteSpace(change.Address)))
            .WithMessage("Each change names what it acted on.")
            .Must(listed => listed is null || listed.All(change => change.Seconds is null or >= 0))
            .WithMessage("A change cannot take less than no time.")
            .Must(listed => listed is null || listed.All(change => change.Error is null || change.Error.Length <= PlannedChangeList.MaxError))
            .WithMessage($"A change's error is kept to {PlannedChangeList.MaxError} characters; the log has the rest.")
            .OverridePropertyName("changes");
        RuleFor(command => command.Omitted).GreaterThanOrEqualTo(0);
    }
}

public sealed class RecordDriftCommandValidator : AbstractValidator<RecordDriftCommand>
{
    public RecordDriftCommandValidator()
    {
        RuleFor(command => command.Drifted)
            .NotNull()
            .Must(listed => listed is null || listed.Count <= PlannedChangeList.MaxListed)
            .WithMessage($"A drift check names at most {PlannedChangeList.MaxListed} resources; count the rest as omitted.")
            .Must(listed => listed is null || listed.All(resource => !string.IsNullOrWhiteSpace(resource.Address)))
            .WithMessage("Each resource is named by its address.")
            .Must(listed => listed is null
                            || listed.All(resource => (resource.Attributes?.Count ?? 0) <= PlannedChangeList.MaxAttributes))
            .WithMessage($"A resource names at most {PlannedChangeList.MaxAttributes} changed attributes.")
            .Must(listed => listed is null || listed.All(resource => IsValues(resource.Before) && IsValues(resource.After)))
            .WithMessage(
                $"A resource's values are one JSON object by name, at most {PlannedChangeList.MaxValues} characters "
                + "a side; leave out values longer than that.")
            .Must(listed => listed is null || listed.All(resource => IsNamed(resource.Kubernetes)))
            .WithMessage("A Kubernetes object is named by its kind and its name.")
            .OverridePropertyName("drifted");
        RuleFor(command => command.Omitted).GreaterThanOrEqualTo(0);
        RuleFor(command => command.Unchanged)
            .Must(listed => listed is null || listed.Count <= PlannedChangeList.MaxListed)
            .WithMessage($"A drift check names at most {PlannedChangeList.MaxListed} unchanged resources; count the rest as omitted.")
            .Must(listed => listed is null || listed.All(resource => !string.IsNullOrWhiteSpace(resource.Address)))
            .WithMessage("Each resource is named by its address.")
            .Must(listed => listed is null || listed.All(resource => IsValues(resource.Values)))
            .WithMessage(
                $"A resource's values are one JSON object by name, at most {PlannedChangeList.MaxValues} characters; "
                + "leave out values longer than that.")
            .Must(listed => listed is null || listed.All(resource => IsNamed(resource.Kubernetes)))
            .WithMessage("A Kubernetes object is named by its kind and its name.")
            .OverridePropertyName("unchanged");
        RuleFor(command => command.UnchangedOmitted).GreaterThanOrEqualTo(0);
    }

    private static bool IsNamed(KubernetesObjectInput? named) => ResourceValuesValidation.IsNamed(named);

    private static bool IsValues(string? json) => ResourceValuesValidation.IsValues(json);
}

public sealed class RecordOutputsCommandValidator : AbstractValidator<RecordOutputsCommand>
{
    public RecordOutputsCommandValidator()
    {
        RuleFor(command => command.Standing)
            .Must(listed => listed is null || listed.Count <= PlannedChangeList.MaxListed)
            .WithMessage($"What stands names at most {PlannedChangeList.MaxListed} resources; count the rest as omitted.")
            .Must(listed => listed is null || listed.All(resource => !string.IsNullOrWhiteSpace(resource.Address)))
            .WithMessage("Each resource is named by its address.")
            .Must(listed => listed is null || listed.All(resource => ResourceValuesValidation.IsValues(resource.Values)))
            .WithMessage(
                $"A resource's values are one JSON object, at most {PlannedChangeList.MaxValues} characters; leave out "
                + "values longer than that.")
            .Must(listed => listed is null || listed.All(resource => ResourceValuesValidation.IsNamed(resource.Kubernetes)))
            .WithMessage("A Kubernetes object is named by its kind and its name.")
            .OverridePropertyName("standing");
        RuleFor(command => command.StandingOmitted).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// The shape of a resource that a tool reports together with the values it holds: a resource from a drift check, or one
/// that a deployment left in place.
/// </summary>
internal static class ResourceValuesValidation
{
    /// <summary>No Kubernetes object, or one that names its kind and its name.</summary>
    public static bool IsNamed(KubernetesObjectInput? named) =>
        named is null || (!string.IsNullOrWhiteSpace(named.Kind) && !string.IsNullOrWhiteSpace(named.Name));

    /// <summary>No values, or one JSON object that is no longer than the values of one resource may be.</summary>
    public static bool IsValues(string? json)
    {
        if (json is null)
            return true;
        if (json.Length > PlannedChangeList.MaxValues)
            return false;

        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

internal static class PlannedChangeValidation
{
    /// <summary>
    /// The shape rules for a plan's changes: each change names the address it is about, and the plan lists no more
    /// changes than a report keeps.
    /// </summary>
    public static void PlannedChangeRules<T>(
        this AbstractValidator<T> validator,
        Func<T, IReadOnlyList<PlannedChangeInput>?> changes,
        Func<T, int> omitted)
    {
        validator.RuleFor(command => changes(command))
            .Must(listed => listed is null || listed.Count <= PlannedChangeList.MaxListed)
            .WithMessage($"A plan names at most {PlannedChangeList.MaxListed} changes; count the rest as omitted.")
            .Must(listed => listed is null || listed.All(change => !string.IsNullOrWhiteSpace(change.Address)))
            .WithMessage("Each change names what it acts on.")
            .OverridePropertyName("changes");
        validator.RuleFor(command => omitted(command)).GreaterThanOrEqualTo(0).OverridePropertyName("omitted");
    }
}

public sealed class DecideWorkflowStepCommandValidator : AbstractValidator<DecideWorkflowStepCommand>
{
    public DecideWorkflowStepCommandValidator()
    {
        RuleFor(command => command.GroupExecutionId).RequiredId();
        RuleFor(command => command.StepKey).NotEmpty();
        this.DecisionRules(command => command.Decisions);
    }
}

public sealed class DecideDestinationCommandValidator : AbstractValidator<DecideDestinationCommand>
{
    public DecideDestinationCommandValidator()
    {
        RuleFor(command => command.GroupExecutionId).RequiredId();
        this.DecisionRules(command => command.Decisions);
    }
}

internal static class DecisionValidation
{
    /// <summary>At least one policy decided, each naming its policy and its decision.</summary>
    public static void DecisionRules<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<PolicyDecisionInput>> decisions)
    {
        validator.RuleFor(command => decisions(command)).NotEmpty().OverridePropertyName("decisions");
        validator.RuleForEach(command => decisions(command))
            .ChildRules(decision =>
            {
                decision.RuleFor(item => item.PolicyId).RequiredId();
                decision.RuleFor(item => item.Decision).NotEmpty();
            })
            .OverridePropertyName("decisions");
    }
}
