using Lembos.Core.Delivery;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An environment's slots in the order a release reaches them (ADR005): each names the slots it depends on, and the
/// destinations are read from that — the one rule every path made from slots shares.
/// </summary>
[TestClass]
public class SlotOrderTests
{
    private static OrderedSlot Slot(string name, params string[] dependsOn) => new(name, dependsOn);

    // Why: slots run in parallel unless one depends on another; an environment that orders nothing rolled out a slot at a
    // time would take as many rollouts as it has slots, for an order nobody asked for.
    [TestMethod]
    public void SlotsDependingOnNothing_AreOneDestination_InTheOrderGiven()
    {
        // When
        var destinations = SlotOrder.Rounds([Slot("eu-west"), Slot("eu-north"), Slot("us-east")]);

        // Then
        Assert.HasCount(1, destinations);
        Assert.AreSequenceEqual(["eu-west", "eu-north", "us-east"], [.. destinations[0]]);
    }

    // Why: a slot waits for every slot it depends on and for nothing more — one destination after the latest of them, beside
    // the others that are due then, never held back to the last destination nor let in before what it depends on.
    [TestMethod]
    public void ASlot_ComesOneDestinationAfterTheLatestItDependsOn()
    {
        // When
        var destinations = SlotOrder.Rounds(
            [Slot("canary"), Slot("eu-west", "canary"), Slot("us-east", "canary", "eu-west"), Slot("apac")]);

        // Then
        Assert.HasCount(3, destinations);
        Assert.AreSequenceEqual(["canary", "apac"], [.. destinations[0]]);
        Assert.AreSequenceEqual(["eu-west"], [.. destinations[1]]);
        Assert.AreSequenceEqual(["us-east"], [.. destinations[2]]);
    }

    // Why: a path covers only some slots — a spec placed in two of five, or a draining one left out — and a slot
    // depending on one outside it would otherwise wait for a slot this path never reaches.
    [TestMethod]
    public void ASlotDependingOnOneNotGiven_DependsOnNothingAmongThem()
    {
        // When
        var destinations = SlotOrder.Rounds([Slot("eu-west"), Slot("eu-north", "draining")]);

        // Then
        Assert.AreSequenceEqual(["eu-west", "eu-north"], [.. destinations.Single()]);
    }

    // Why: an order that comes back round has no first slot; reading destinations from it would recurse forever, so
    // it is found to be refused, and never read.
    [TestMethod]
    public void AnOrderGoingRound_IsFound_AndNeverRead()
    {
        // Given
        OrderedSlot[] slots = [Slot("eu-west", "us-east"), Slot("eu-north", "eu-west"), Slot("us-east", "eu-north")];

        // When / Then
        Assert.IsNotNull(SlotOrder.FindCycle(slots));
        Assert.IsNull(SlotOrder.FindCycle([Slot("eu-west"), Slot("eu-north", "eu-west")]));
        Assert.ThrowsExactly<InvalidOperationException>(() => SlotOrder.Rounds(slots));
    }

    // Why: a stage's own rounds meet a change to its slots without a refusal and without a silent reorder — a slot taken
    // away leaves its round, an emptied round goes, and a slot added deploys after every slot the author ordered rather
    // than beside one they meant to come first (ADR015).
    [TestMethod]
    public void RoundsFitted_DropWhatLeft_AndPutWhatJoinedInALastRoundOfItsOwn()
    {
        // When
        var fitted = SlotOrder.Fit([["eu-west", "gone"], ["gone-too"], ["eu-north"]], ["eu-north", "eu-west", "us-east"]);

        // Then
        Assert.HasCount(3, fitted);
        Assert.AreSequenceEqual(["eu-west"], [.. fitted[0]]);
        Assert.AreSequenceEqual(["eu-north"], [.. fitted[1]]);
        Assert.AreSequenceEqual(["us-east"], [.. fitted[2]]);
    }

    // Why: rounds are a stage's barriers — a slot waits for the whole round before it, and a round with none of the slots
    // being deployed (all draining, say) is passed over rather than waited for for ever.
    [TestMethod]
    public void InRounds_ASlotWaitsForTheNearestEarlierRoundWithAnyOfThem()
    {
        // When
        var waits = SlotOrder.WaitsInRounds([["canary"], ["eu-west", "eu-north"], ["draining"], ["us-east"]],
            ["us-east", "eu-north", "eu-west", "canary"]);

        // Then
        Assert.IsEmpty(waits["canary"]);
        Assert.AreSequenceEqual(["canary"], [.. waits["eu-west"]]);
        Assert.AreSequenceEqual(["canary"], [.. waits["eu-north"]]);
        Assert.AreSequenceEqual(["eu-west", "eu-north"], [.. waits["us-east"]]);
    }
}
