using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Workspace.Specs;
using SlotState = Lembos.Orchestrator.GraphQL.Client.SlotState;

namespace Lembos.Portal.Components.Tests;

/// <summary>The environments a spec version can name, read into the designer's terms.</summary>
[TestClass]
public class SpecDeliveryViewTests
{
    private static readonly DateTimeOffset Deadline = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    // Why: the designer refuses a draining slot because the server refuses a version naming one. The state is kept on
    // the slot's instance; read from anywhere else, the designer offers the slot and the publish is refused later.
    [TestMethod]
    public void ASlotsState_IsReadFromItsInstance()
    {
        // Given
        var environment = Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes>(new
        {
            Id = Guid.CreateVersion7(),
            QualifiedName = "prod",
            Stage = "prod",
            StageOrder = 40,
            EffectiveVersion = Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_EffectiveVersion>(new
            {
                Slots = (IReadOnlyList<IGetSpecAuthoring_EnvironmentsConnection_Nodes_EffectiveVersion_Slots>)
                [
                    Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_EffectiveVersion_Slots>(new { Name = "eu-west" }),
                    Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_EffectiveVersion_Slots>(new { Name = "eu-north" }),
                    Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_EffectiveVersion_Slots>(new { Name = "us-east" })
                ]
            }),
            Instances = (IReadOnlyList<IGetSpecAuthoring_EnvironmentsConnection_Nodes_Instances>)
            [
                Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_Instances>(new
                {
                    SlotName = "eu-west", SlotState = (SlotState?)SlotState.Draining, DrainingUntil = (DateTimeOffset?)Deadline
                }),
                Stub.Of<IGetSpecAuthoring_EnvironmentsConnection_Nodes_Instances>(new
                {
                    SlotName = "eu-north", SlotState = (SlotState?)SlotState.Schedulable
                })
            ]
        });

        // When
        var slots = SpecDeliveryView.Environments([environment], [new DesignStage("prod", 40, true)]).Single().Slots;

        // Then
        var draining = slots.Single(slot => slot.Name == "eu-west");
        Assert.AreEqual(DeliveryDesign.DrainingState, draining.State);
        Assert.AreEqual(Deadline, draining.DrainingUntil);
        Assert.IsTrue(draining.Realised);

        Assert.AreEqual(nameof(SlotState.Schedulable), slots.Single(slot => slot.Name == "eu-north").State);

        var unbuilt = slots.Single(slot => slot.Name == "us-east");
        Assert.IsNull(unbuilt.State);
        Assert.IsFalse(unbuilt.Realised);
        Assert.DoesNotContain("eu-west", DeliveryDesign.Nameable(new DesignEnvironment(Guid.Empty, "prod", "prod", 40, true, slots)));
    }
}
