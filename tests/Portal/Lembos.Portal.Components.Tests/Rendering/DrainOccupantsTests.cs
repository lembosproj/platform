using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>What a drain's wait lists: each placement still in the slot, from the server's drain plan.</summary>
[TestClass]
public sealed class DrainOccupantsTests : PortalTestContext
{
    private static readonly Guid PlacementId = Guid.CreateVersion7();

    // Why: a count says how long the wait is, not whose move it is. Each placement links to its page, where its owner
    // moves it or tears it down, and says what it needs before it is gone.
    [TestMethod]
    public void EachPlacementStillInTheSlot_IsListed_WithWhatItNeeds_AndLinksToIt()
    {
        // Given
        Answers[typeof(IGetDrainOccupantsResult)] = Stub.Of<IGetDrainOccupantsResult>(new
        {
            SlotDrainPlan = Stub.For<IGetDrainOccupantsResult>(nameof(IGetDrainOccupantsResult.SlotDrainPlan), new
            {
                IsOverdue = false,
                Occupants = Stub.ListFor<IGetDrainOccupants_SlotDrainPlan>(nameof(IGetDrainOccupants_SlotDrainPlan.Occupants), new
                {
                    WorkloadInstanceId = PlacementId,
                    SubjectType = "resource",
                    SubjectName = "ordering/orders-db",
                    Lifecycle = InstanceLifecycle.Pending,
                    Action = SlotOccupantAction.NewSpecVersion,
                    Blocked = false,
                    Detail = "Its spec version still names this slot."
                })
            })
        });

        // When
        var cut = Render<DrainOccupants>(parameters => parameters
            .Add(list => list.EnvironmentId, Guid.CreateVersion7())
            .Add(list => list.SlotName, "eu-north"));

        // Then
        cut.WaitForAssertion(() => Assert.Contains("ordering/orders-db", cut.Find(".drain-occupants").TextContent));
        Assert.AreEqual(EntityTypes.WorkloadInstances.HrefFor(PlacementId), cut.Find(".drain-occupants a").GetAttribute("href"));
        Assert.Contains("a new spec version", cut.Find(".drain-occupants tbody").TextContent);
        Assert.Contains("Its spec version still names this slot.", cut.Find(".drain-occupants tbody").TextContent);
    }
}
