using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class ProgressEventsTests
{
    // Why: an event marked as progress writes no audit entry, so the mark decides what the trail can never answer.
    // The list is short enough to read, and each entry is a decision: a fact somebody asked for, decided or ended
    // marked by mistake would vanish from the trail with nothing failing.
    [TestMethod]
    public void TheEventsThatWriteNoEntry_AreProgressOrDeliveryBookkeeping()
    {
        var progress = typeof(IDomainEvent).Assembly.GetTypes()
            .Where(type => typeof(IProgressEvent).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false })
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

        Assert.AreSequenceEqual(
            [
                "DocumentationReadRequestedDomainEvent",
                "DocumentationReadStartedDomainEvent",
                "GroupExecutionEndedDomainEvent",
                "GroupExecutionReachedDomainEvent",
                "InboxChangedDomainEvent",
                "NotificationDeliveryOwedDomainEvent",
                "NotificationDeliveryRecordedDomainEvent",
                "NotificationDeliverySettledDomainEvent",
                "NotificationDestinationCodePostSettledDomainEvent",
                "StateFileLockedDomainEvent",
                "StateFileUnlockedDomainEvent",
                "StateFileWrittenDomainEvent",
                "StepExecutionChangedDomainEvent",
                "StepTranscriptRemovedDomainEvent",
                "WebhookDeliveredDomainEvent",
                "WebhookDeliveryOwedDomainEvent",
                "WebhookDeliveryRecordedDomainEvent"
            ],
            [.. progress],
            "The events that write no audit entry changed. Each is a decision: add it here if it is progress the "
            + "aggregate already records, and leave it out if anybody would ask the trail about it.");
    }
}
