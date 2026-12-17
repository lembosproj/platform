using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

public record WorkflowCreatedDomainEvent(
    Guid WorkflowId,
    string Type,
    string SubjectType,
    Guid SubjectId) : IDomainEvent
{
    public Guid EntityId => WorkflowId;
    public string EntityType => AutomationEntityTypes.Workflow;
    public string EventName => "workflow-created";

    public string Describe() => $"Created as {Term(Type)} of {Article.Before(Term(SubjectType))}";
}

public record WorkflowAttemptStartedDomainEvent(
    Guid WorkflowId,
    string Type,
    string SubjectType,
    Guid SubjectId,
    int Attempt) : IDomainEvent
{
    public Guid EntityId => WorkflowId;
    public string EntityType => AutomationEntityTypes.Workflow;
    public string EventName => "workflow-attempt-started";

    public string Describe() => Attempt == 1 ? "Started" : $"Retried as attempt {Attempt}";
}

public record WorkflowAttemptEndedDomainEvent(
    Guid WorkflowId,
    string Type,
    string SubjectType,
    Guid SubjectId,
    int Attempt,
    string Status,
    string? Reason) : IDomainEvent
{
    public Guid EntityId => WorkflowId;
    public string EntityType => AutomationEntityTypes.Workflow;
    public string EventName => "workflow-attempt-ended";

    public string Describe() => Because($"Attempt {Attempt} {Term(Status)}", Reason);
}

/// <remarks>
/// It names the workflow's type and the step's, so the trigger that starts a group's apply half once its policy step
/// passes reads it without loading anything.
/// </remarks>
/// <param name="GroupType">
/// The type of the step's group. A policy step that passes at an instance step group starts its apply half, and at a
/// destination it moves the release on there.
/// </param>
/// <param name="Reached">
/// Whether the group had been reached. A group passed over whole before it was reached, with every step marked
/// inactive, starts nothing.
/// </param>
public record StepExecutionChangedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string StepKey,
    string StepType,
    string Status,
    string? GroupType = null,
    bool Reached = false) : IProgressEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "step-execution-changed";

    public string Describe() => $"Step {StepKey} of {GroupKey} {Term(Status)}";
}

/// <param name="InstanceId">The instance or drained slot its group holds; null for any other group.</param>
/// <param name="NotBefore">When a grace it waits out ends, which is when its work may start; null for none.</param>
/// <param name="GroupType">The type of group reached: a tool's group starts a plan half, a drain a wait.</param>
public record GroupExecutionReachedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string SubjectType,
    Guid SubjectId,
    Guid? InstanceId,
    DateTimeOffset? NotBefore = null,
    string? GroupType = null) : IProgressEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-reached";

    public string Describe() => $"{GroupKey} reached";
}

/// <param name="InstanceId">The instance or drained slot its group held; null for any other group.</param>
/// <param name="GroupType">
/// The type of group that ended, so that what a destination's owners were told it waited for is closed with it.
/// </param>
public record GroupExecutionEndedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string Status,
    string SubjectType,
    Guid SubjectId,
    Guid? InstanceId,
    string? GroupType = null) : IProgressEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-ended";

    public string Describe() => $"{GroupKey} {Term(Status)}";
}

/// <param name="AtRest">
/// Whether nothing ran in it, so it ended at once. Otherwise the trigger asks the worker to stop the step that runs.
/// </param>
public record GroupExecutionCancellationRequestedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string Reason,
    bool AtRest) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-cancellation-requested";

    public string Describe() => Because($"Asked {GroupKey} to stop", Reason);
}

/// <param name="Reason">Why the person skipped it, as the audit log keeps it.</param>
public record GroupExecutionGraceSkippedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string Reason) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-grace-skipped";

    public string Describe() => Because($"Skipped the grace of {GroupKey}", Reason);
}

public record GroupExecutionSupersededDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string Reason) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-superseded";

    public string Describe() => Because($"{GroupKey} was superseded", Reason);
}

/// <param name="ApprovalsAsked">How many approvals it asks for, across its requirements.</param>
/// <param name="GroupType">Whether it waits at an instance's plan or at a release's destination.</param>
public record ApprovalAskedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string StepKey,
    string SubjectType,
    Guid SubjectId,
    int ApprovalsAsked,
    string? GroupType = null) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "approval-asked";

    public string Describe() => $"{GroupKey} waits for {Count(ApprovalsAsked, "approval")}";
}

/// <param name="Approvals">How many approvals the step has, for every policy together.</param>
/// <param name="PolicyId">The policy they agreed for.</param>
/// <param name="StillAsked">Whether another policy that still waits could take their approval too.</param>
public record StepApprovalRecordedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    int Attempt,
    string GroupKey,
    string StepKey,
    Guid ApprovedById,
    int Approvals,
    Guid? PolicyId = null,
    bool StillAsked = false) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "step-approval-recorded";

    public string Describe() => $"Approved {GroupKey} ({Count(Approvals, "approval")} so far)";
}

/// <param name="GroupType">Whether it was agreed at an instance's plan or at a release's destination.</param>
/// <param name="ReleasedBecause">
/// Set where the last policy still asking stopped gating work rather than anybody agreeing: why it stopped.
/// </param>
public record StepApprovedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string StepKey,
    string SubjectType,
    Guid SubjectId,
    int Approvals,
    string? GroupType = null,
    string? ReleasedBecause = null) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "step-approved";

    public string Describe() => ReleasedBecause is null
        ? $"{GroupKey} approved"
        : $"{GroupKey} no longer waits for approval: {ReleasedBecause}";
}

/// <param name="PolicyId">The policy they said no for.</param>
public record StepRejectedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string StepKey,
    string SubjectType,
    Guid SubjectId,
    Guid RejectedById,
    string Reason,
    Guid? PolicyId = null) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "step-rejected";

    public string Describe() => Because($"{GroupKey} rejected", Reason);
}

public record GroupExecutionFailedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string WorkflowType,
    int Attempt,
    string GroupKey,
    string StepKey,
    string SubjectType,
    Guid SubjectId,
    string Error,
    string? GroupType = null) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "group-execution-failed";

    public string Describe() => Because($"{GroupKey} failed at {StepKey}", Error);
}

public record StepTranscriptRemovedDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    string StepKey,
    string StepType,
    long Bytes,
    string Policy) : IProgressEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "step-transcript-removed";

    public string Describe() => $"The transcript of {StepKey} was removed: {Policy}";
}

public record DestinationAwaitsDependencyDomainEvent(
    Guid GroupExecutionId,
    Guid WorkflowId,
    int Attempt,
    string GroupKey,
    string StepKey,
    string SubjectType,
    Guid SubjectId,
    string DependencyType,
    Guid DependencyId,
    string DependencyName,
    string Reason) : IDomainEvent
{
    public Guid EntityId => GroupExecutionId;
    public string EntityType => AutomationEntityTypes.GroupExecution;
    public string EventName => "destination-awaits-dependency";

    public string Describe() => Because($"{GroupKey} waits for {DependencyName}", Reason);
}

public record ReleaseWorkflowAbandonedDomainEvent(
    Guid WorkflowId,
    string SubjectType,
    Guid SubjectId,
    string Name,
    string Reason) : IDomainEvent
{
    public Guid EntityId => WorkflowId;
    public string EntityType => AutomationEntityTypes.Workflow;
    public string EventName => "release-abandoned";

    public string Describe() => Because($"Abandoned {Name}", Reason);
}

public record ReleaseReachedProductionDomainEvent(Guid WorkflowId, string SubjectType, Guid SubjectId) : IDomainEvent
{
    public Guid EntityId => WorkflowId;
    public string EntityType => AutomationEntityTypes.Workflow;
    public string EventName => "release-reached-production";

    public string Describe() => "Reached production";
}
