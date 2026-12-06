using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>Which events tell people what, and which answer what they were told (ADR019).</summary>
[TestClass]
public class NotificationMapTests
{
    private static readonly Guid PromotionId = Guid.CreateVersion7();
    private static readonly Guid Person = Guid.CreateVersion7();
    private static readonly Guid Elsewhere = Guid.CreateVersion7();

    private static readonly Guid GroupId = Guid.CreateVersion7();

    private static string Group(string what) => $"group-execution/{GroupId}/{what}";

    public static IEnumerable<object[]> Cases =>
    [
        [new ApprovalAskedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "approval", "resource", Elsewhere, 1),
            new[] { NotificationCue.Raise(NotificationTopic.PlanApprovalNeeded, Group("approval")) }],
        [new StepApprovalRecordedDomainEvent(GroupId, Elsewhere, 1, "slot-eu", "approval", Person, 1),
            new[] { NotificationCue.Settle(Group("approval"), "You approved", onlyFor: Person) }],
        // Agreed for one policy while another that still waits would take them too: the request stays open for them.
        [new StepApprovalRecordedDomainEvent(GroupId, Elsewhere, 1, "slot-eu", "approval", Person, 1, Guid.CreateVersion7(), StillAsked: true),
            Array.Empty<NotificationCue>()],
        [new StepApprovedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "approval", "resource", Elsewhere, 1),
            new[] { NotificationCue.Settle(Group("approval"), "Approved") }],
        // Nobody agreed: the last policy that asked was suspended, and the request is answered by that.
        [new StepApprovedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "approval", "resource", Elsewhere, 0,
                ReleasedBecause: "default/four-eyes was suspended: under review"),
            new[] { NotificationCue.Settle(Group("approval"), "No longer asked: default/four-eyes was suspended: under review") }],
        [new StepRejectedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "approval", "resource", Elsewhere, Person, "too risky"),
            new[] { NotificationCue.Settle(Group("approval"), "Rejected: too risky") }],
        [new GroupExecutionCancellationRequestedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "wrong version", AtRest: true),
            new[] { NotificationCue.Settle(Group("approval"), "Cancelled") }],
        [new GroupExecutionFailedDomainEvent(GroupId, Elsewhere, "Provision", 1, "slot-eu", "apply", "resource", Elsewhere, "boom"),
            new[]
            {
                NotificationCue.Settle(Group("approval"), "Failed"),
                NotificationCue.Raise(NotificationTopic.InstanceWorkFailed, Group("failed"))
            }],
        // A release's destination asks people to agree to the release going there, not to a plan.
        [new ApprovalAskedDomainEvent(GroupId, Elsewhere, "Release", 1, "enter-prod", "approval", "resource", Elsewhere, 1, "Destination"),
            new[] { NotificationCue.Raise(NotificationTopic.ReleaseApprovalNeeded, Group("approval")) }],
        [new GroupExecutionFailedDomainEvent(GroupId, Elsewhere, "Release", 1, "enter-prod", "promotion", "resource", Elsewhere, "blocked", "Destination"),
            new[]
            {
                NotificationCue.Settle(Group("approval"), "Failed"),
                NotificationCue.Raise(NotificationTopic.ReleaseFailed, Group("failed"))
            }],
        [new GroupExecutionSupersededDomainEvent(GroupId, Elsewhere, "Release", 1, "enter-prod", "A newer release."),
            new[] { NotificationCue.Settle(Group("approval"), "Superseded") }],
        // A destination waiting for something nothing builds tells its owners, and its ending settles that, however it ends.
        [new DestinationAwaitsDependencyDomainEvent(
                GroupId, Elsewhere, 1, "enter-prod", "destination", "resource", Elsewhere, "resource", PromotionId, "orders-db", "Waits."),
            new[] { NotificationCue.Raise(NotificationTopic.ReleaseAwaitsDependency, Group("awaits-dependency")) }],
        [new GroupExecutionEndedDomainEvent(GroupId, Elsewhere, "Release", 1, "enter-prod", "Succeeded", "resource", Elsewhere, null, "Destination"),
            new[] { NotificationCue.Settle(Group("awaits-dependency"), "Went on") }],
        [new GroupExecutionEndedDomainEvent(GroupId, Elsewhere, "Release", 1, "enter-prod", "Failed", "resource", Elsewhere, null, "Destination"),
            new[] { NotificationCue.Settle(Group("awaits-dependency"), "Failed") }],
        [new ExecutionTargetVerificationChangedDomainEvent(Elsewhere, "eu", "Unreachable", null),
            new[] { NotificationCue.Raise(NotificationTopic.CheckFailed, $"execution-target/{Elsewhere}/verification") }],
        [new ExecutionTargetVerificationChangedDomainEvent(Elsewhere, "eu", "Reachable", null),
            new[] { NotificationCue.Settle($"execution-target/{Elsewhere}/verification", "Recovered") }],
        [new CredentialVerificationChangedDomainEvent(Elsewhere, "gh", "SourceAccess", "Git", "Unauthorized", null),
            new[] { NotificationCue.Raise(NotificationTopic.CheckFailed, $"credential/{Elsewhere}/SourceAccess/Git/verification") }],
        [new BlueprintVersionAvailabilityChangedDomainEvent(Elsewhere, PromotionId, "1.0.0", "Available", "NotFound", null),
            new[] { NotificationCue.Raise(NotificationTopic.CheckFailed, $"blueprint-version/{PromotionId}/availability") }],
        [new BlueprintVersionAvailabilityChangedDomainEvent(Elsewhere, PromotionId, "1.0.0", "NotFound", "Available", null),
            new[] { NotificationCue.Settle($"blueprint-version/{PromotionId}/availability", "Recovered") }],
        // Drift found at a placement tells its owners; put right by a check or a deployment, or the placement leaving,
        // settles that — one scope per placement, raised again for other drift.
        [new WorkloadInstanceDriftDetectedDomainEvent(Elsewhere, "resource:x", PromotionId, "eu", GroupId, 2),
            new[] { NotificationCue.Raise(NotificationTopic.InstanceDrifted, $"workload-instance/{Elsewhere}/drifted") }],
        [new WorkloadInstanceDriftResolvedDomainEvent(Elsewhere, "resource:x", PromotionId, "eu", nameof(DriftResolution.Check)),
            new[] { NotificationCue.Settle($"workload-instance/{Elsewhere}/drifted", "No drift found") }],
        [new WorkloadInstanceDriftResolvedDomainEvent(Elsewhere, "resource:x", PromotionId, "eu", nameof(DriftResolution.Deployment)),
            new[] { NotificationCue.Settle($"workload-instance/{Elsewhere}/drifted", "Deployed again") }],
        [new WorkloadInstanceTerminatedDomainEvent(Elsewhere, "resource:x", PromotionId, "eu"),
            new[]
            {
                NotificationCue.Settle($"workload-instance/{Elsewhere}/drain-overdue", "Left the slot"),
                NotificationCue.Settle($"workload-instance/{Elsewhere}/drifted", "Left the slot")
            }]
    ];

    // Why: the map is the whole list of what anybody is told; an arm that raised the wrong scope would leave an
    // approval open forever, because the event that answers it would settle a different one.
    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void EachEvent_RaisesOrSettlesTheScopeItConcerns(IDomainEvent domainEvent, NotificationCue[] expected)
    {
        Assert.AreSequenceEqual(expected, [.. NotificationMap.For(domainEvent)]);
    }

    // Why: an ending worded apart from the words SeverityOf reads would be marked as neither — a rejection posted beside
    // the neutral mark, an approval without its tick. A new ending fails here until it is given one.
    [TestMethod]
    public void EachEnding_IsMarkedAsItWent()
    {
        var expected = new Dictionary<string, string>
        {
            ["You approved"] = "Success",
            ["Approved"] = "Success",
            ["Recovered"] = "Success",
            ["Went on"] = "Success",
            ["No drift found"] = "Success",
            ["Deployed again"] = "Success",
            ["Left the slot"] = "Success",
            ["Rejected: too risky"] = "Error",
            ["Failed"] = "Error",
            ["Cancelled"] = "Normal",
            ["Superseded"] = "Normal",
            // The work goes on, but nobody approved it: neither a tick nor an error.
            ["No longer asked: default/four-eyes was suspended: under review"] = "Normal"
        };

        var endings = Cases.SelectMany(@case => (NotificationCue[])@case[1]).Select(cue => cue.Settlement).OfType<string>();

        foreach (var ending in endings.Distinct())
            Assert.AreEqual(expected[ending], NotificationMap.SeverityOf(ending), ending);
    }

    // Why: only a release's destination waits for what it reads; settling on every group's end would look for a
    // notification on each of them.
    [TestMethod]
    public void AGroupThatIsNoDestinationEnding_SettlesNothing()
    {
        Assert.IsEmpty(NotificationMap.For(new GroupExecutionEndedDomainEvent(
            GroupId, Elsewhere, "Release", 1, "enter-prod/eu", "Succeeded", "resource", Elsewhere, Elsewhere, "Release")));
    }

    // Why: a check asked for again resets to Unknown before it answers; treating that as a failure would notify
    // everybody every time a credential is edited.
    [TestMethod]
    public void ACheckGoingBackToUnknown_TellsNobody()
    {
        Assert.IsEmpty(NotificationMap.For(new ExecutionTargetVerificationChangedDomainEvent(Elsewhere, "eu", "Unknown", null)));
    }
}
