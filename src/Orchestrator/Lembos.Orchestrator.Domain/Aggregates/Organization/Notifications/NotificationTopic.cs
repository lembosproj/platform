namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>What a notification is about: the questions people wait on, and the failures they must hear of.</summary>
public enum NotificationTopic
{
    ReleaseApprovalNeeded = 1,
    PlanApprovalNeeded = 2,
    ReleaseFailed = 3,
    InstanceWorkFailed = 4,
    CheckFailed = 5,

    /// <summary>
    /// A release waits at a destination for something its version reads, which nothing is building there.
    /// </summary>
    ReleaseAwaitsDependency = 6,

    /// <summary>A placement is still in a slot that its drain meant to be empty by now.</summary>
    DrainOverdue = 7,

    /// <summary>
    /// A drift check found that what is deployed at a placement changed outside Lembos, or drifted differently than
    /// before (ADR005).
    /// </summary>
    InstanceDrifted = 8
}
