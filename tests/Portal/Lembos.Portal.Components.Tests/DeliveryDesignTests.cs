using Lembos.Core.Delivery;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The designer's pipeline of stages, and the graph and intent it states (ADR005).
/// </summary>
/// <remarks>
/// Nobody draws an edge in the designer, so these rules are the whole of what an author's stages mean. A rule that
/// drifted would publish a pipeline nobody arranged.
/// </remarks>
[TestClass]
public class DeliveryDesignTests
{
    private static readonly DesignStage[] Stages =
    [
        new("dev", 10, false),
        new("test", 20, false),
        new("staging", 30, false),
        new("prod", 40, true)
    ];

    private static readonly DesignEnvironment Dev =
        new(Guid.CreateVersion7(), "dev", "dev", 10, false, [new DesignSlot("default", [])]);

    private static readonly DesignEnvironment Test =
        new(Guid.CreateVersion7(), "test", "test", 20, false, [new DesignSlot("default", [])]);

    private static readonly DesignEnvironment Staging =
        new(Guid.CreateVersion7(), "staging", "staging", 30, false, [new DesignSlot("default", [])]);

    private static readonly DesignEnvironment Prod = new(
        Guid.CreateVersion7(), "northwind/prod", "prod", 40, true,
        [
            new DesignSlot("eu-north", []),
            new DesignSlot("eu-west", ["eu-north"]),
            new DesignSlot("us-east", ["eu-north"]),
            new DesignSlot("old", [], DeliveryDesign.DrainingState)
        ]);

    private static readonly DesignEnvironment Preview =
        new(Guid.CreateVersion7(), "preview", "dev", 10, false, [new DesignSlot("default", [])]);

    /// <summary>Dev, then staging, then prod — each added after the one below it, as an author adds them.</summary>
    private static DeliveryDesign Pipeline()
    {
        var design = DeliveryDesign.Empty(Stages);
        design.HasPath = true;
        design.Add(Dev);
        design.Add(Staging);
        design.Add(Prod);
        return design;
    }

    private static string[] Edges(DeliveryDesign design) =>
        [.. design.Edges().Select(edge => $"{edge.From ?? "·"}>{edge.To}").Order(StringComparer.Ordinal)];

    // Why: a stage is one node of the path, an environment once. It runs in every slot the environment can take new
    // work in unless told otherwise, and the order between them stays the environment's: the stage holds no order.
    [TestMethod]
    public void AnEnvironmentOpensAsOneStage_InEverySlotItCanTakeNewWorkIn()
    {
        var prod = Pipeline().BoxOf(Prod.Id)!;

        Assert.AreSequenceEqual(["eu-north", "eu-west", "us-east"], prod.Slots);
        Assert.AreEqual("northwind-prod", prod.Key);
    }

    // Why: a stage named after its environment is keyed as the server keys that environment's node when a version draws
    // no pipeline (IntentReleasePath.KeyOf). Were they not, a release's destinations would be named one way or the other
    // depending on whether its version's author drew the stages.
    [TestMethod]
    public void AStageIsKeyedAsTheServerKeysIt()
    {
        Assert.AreEqual("northwind-prod", DeliveryDesign.KeyFor("northwind/prod"));
        Assert.AreEqual("prod-eu", DeliveryDesign.KeyFor("Prod EU"));
    }

    // Why: the whole point of deriving edges. A stage is entered from what it runs after, and the first stage is the
    // way in.
    [TestMethod]
    public void TheEdgesAreTheStages()
    {
        Assert.AreSequenceEqual(["dev>staging", "staging>northwind-prod", "·>dev"], Edges(Pipeline()));
    }

    // Why: a new stage runs after the nearest stage below it that is already there — and only that, so adding prod
    // before dev leaves prod first until the author says otherwise.
    [TestMethod]
    public void ANewStageRunsAfterTheNearestBelowIt()
    {
        var design = DeliveryDesign.Empty(Stages);
        design.HasPath = true;
        design.Add(Prod);
        design.Add(Dev);

        Assert.IsEmpty(design.BoxOf(Prod.Id)!.After);
        Assert.IsEmpty(design.BoxOf(Dev.Id)!.After);
    }

    // Why: running alongside is what makes a fan-out and a join. Test and staging both follow dev, and prod waits
    // for both of them.
    [TestMethod]
    public void StagesAlongsideEachOther_ShareWhatTheyFollow_AndAStageCanWaitForBoth()
    {
        var design = DeliveryDesign.Empty(Stages);
        design.HasPath = true;
        var dev = design.Add(Dev);
        var test = design.Add(Test, after: [dev]);
        var staging = design.Add(Staging, after: [dev]);
        design.Add(Prod, after: [test, staging]);

        Assert.AreSequenceEqual(
            ["dev>staging", "dev>test", "staging>northwind-prod", "test>northwind-prod", "·>dev"], Edges(design));

        Assert.HasCount(3, design.Columns());
        Assert.HasCount(2, design.Columns()[1]);
    }

    // Why: a release moves forward. A stage offered as something to run after never includes itself or anything
    // that already runs after it, and asking for one anyway is ignored.
    [TestMethod]
    public void AStageCannotRunAfterWhatRunsAfterIt()
    {
        var design = Pipeline();
        var dev = design.BoxOf(Dev.Id)!;
        var prod = design.BoxOf(Prod.Id)!;

        Assert.IsEmpty(design.CanRunAfter(dev));

        design.SetAfter(dev, [prod]);

        Assert.IsEmpty(dev.After);
    }

    // Why: taking a stage out of the middle joins what was either side of it, rather than leaving prod entered
    // straight after release.
    [TestMethod]
    public void RemovingAStage_JoinsWhatWasEitherSideOfIt()
    {
        var design = Pipeline();
        design.Remove(Staging.Id);

        Assert.AreSequenceEqual([design.BoxOf(Dev.Id)], design.BoxOf(Prod.Id)!.After);
    }

    // Why: the intent is derived, not kept apart — which is what ended the step that proposed a path for an
    // environment removed one step earlier.
    [TestMethod]
    public void TheIntentIsEachStagesSlots()
    {
        var intent = Pipeline().Intent();

        Assert.AreSequenceEqual(
            ["eu-north", "eu-west", "us-east"], [.. intent.Single(entry => entry.EnvironmentId == Prod.Id).SlotNames], SequenceOrder.InAnyOrder);
    }

    // Why: choosing the slots is not a reason to forget what the stage runs after, or the name it goes by.
    [TestMethod]
    public void ChoosingTheSlots_KeepsWhatTheStageRunsAfter()
    {
        var design = Pipeline();
        var prod = design.BoxOf(Prod.Id)!;
        var after = prod.After.ToList();

        design.SetSlots(prod, ["us-east", "eu-north", "us-east"]);

        Assert.AreSequenceEqual(["us-east", "eu-north"], prod.Slots);
        Assert.AreSequenceEqual(after, prod.After);
        Assert.AreEqual("northwind-prod", prod.Key);
    }

    // Why: a stage's name is what a release records reaching, and its key is made from it.
    [TestMethod]
    public void NamingAStage_KeysIt()
    {
        var design = Pipeline();
        var prod = design.BoxOf(Prod.Id)!;

        design.Rename(prod, "production");

        Assert.AreEqual("production", prod.Key);

        design.Rename(prod, "  ");

        Assert.IsNull(prod.Name);
        Assert.AreEqual("northwind-prod", prod.Key);
    }

    // Why: reopening a draft keeps the stage's name — read back from the key it made — and a key no name makes is
    // kept as written rather than renamed on the next save.
    [TestMethod]
    public void AStagesNameIsReadBackFromItsKey()
    {
        var written = Pipeline();
        written.Rename(written.BoxOf(Prod.Id)!, "production");

        var read = DeliveryDesign.Read(Stages, Environments, written.Intent(), Nodes(written), Stored(written))!;
        Assert.AreEqual("production", read.BoxOf(Prod.Id)!.Name);

        var odd = Pipeline();
        odd.BoxOf(Prod.Id)!.Key = "Prod.EU";

        var kept = DeliveryDesign.Read(Stages, Environments, odd.Intent(), Nodes(odd), Stored(odd))!.BoxOf(Prod.Id)!;
        Assert.IsTrue(kept.KeyAsWritten);
        Assert.IsNull(kept.Name);
        Assert.AreEqual("Prod.EU", kept.Key);
    }

    [TestMethod]
    public void WithNoPathOnlyTheIntentIsWritten()
    {
        var design = Pipeline();
        design.HasPath = false;

        Assert.IsEmpty(design.Edges());
        Assert.HasCount(3, design.Intent());
    }

    // ── Reading back ──

    private static IReadOnlyList<StoredNode> Nodes(DeliveryDesign design) =>
        [.. design.Boxes.Select(box => new StoredNode(box.Key, box.EnvironmentId))];

    private static IReadOnlyList<StoredEdge> Stored(DeliveryDesign design) =>
        [.. design.Edges().Select(edge => new StoredEdge(edge.From, edge.To))];

    private static readonly DesignEnvironment[] Environments = [Dev, Test, Staging, Prod, Preview];

    // Why: what the designer writes it must read back unchanged, or reopening a draft would move things — a join
    // included.
    [TestMethod]
    public void WhatTheDesignerWritesItReadsBack()
    {
        var written = DeliveryDesign.Empty(Stages);
        written.HasPath = true;
        var dev = written.Add(Dev);
        var test = written.Add(Test, after: [dev]);
        var staging = written.Add(Staging, after: [dev]);
        written.Add(Prod, after: [test, staging]);
        written.Add(Preview);

        var read = DeliveryDesign.Read(Stages, Environments, written.Intent(), Nodes(written), Stored(written));

        Assert.IsNotNull(read);
        Assert.AreSequenceEqual(Edges(written), Edges(read));
        Assert.HasCount(2, read.BoxOf(Prod.Id)!.After);
    }

    // Why: a version with intent and no graph opens as a stage per environment it names, walking no path.
    [TestMethod]
    public void AnIntentWithNoGraphOpensWalkingNoPath()
    {
        var read = DeliveryDesign.Read(
            Stages, Environments, [new DesignIntent(Prod.Id, ["eu-north", "eu-west"])], null, null);

        Assert.IsNotNull(read);
        Assert.IsFalse(read.HasPath);
        Assert.AreSequenceEqual(["eu-north", "eu-west"], read.BoxOf(Prod.Id)!.Slots);
    }

    // Why: a graph written through the API that stages cannot draw — here one environment entered as two nodes on
    // two branches — is shown as it is. Redrawing it on the next save would change a pipeline nobody edited.
    [TestMethod]
    public void AGraphTheStagesCannotDrawIsNotRead()
    {
        IReadOnlyList<StoredNode> nodes =
        [
            new("dev", Dev.Id),
            new("prod-a", Prod.Id),
            new("prod-b", Prod.Id)
        ];

        IReadOnlyList<StoredEdge> edges =
        [
            new(null, "dev"),
            new("dev", "prod-a"),
            new("dev", "prod-b")
        ];

        var read = DeliveryDesign.Read(
            Stages, Environments,
            [new DesignIntent(Dev.Id, ["default"]), new DesignIntent(Prod.Id, ["eu-north", "eu-west"])],
            nodes, edges);

        Assert.IsNull(read);
    }

    // Why: a graph that covers less than the intent names would lose the rest of the intent on save.
    [TestMethod]
    public void AGraphCoveringLessThanTheIntentIsNotRead()
    {
        var written = Pipeline();
        var intent = written.Intent().Append(new DesignIntent(Preview.Id, ["default"])).ToList();

        Assert.IsNull(DeliveryDesign.Read(Stages, Environments, intent, Nodes(written), Stored(written)));
    }

    // Why: a stage's own order is the version's, so it is read with the version and written back whole — and a stage
    // that never set one writes none, so its releases keep following the environment's order as it changes (ADR015).
    [TestMethod]
    public void AStagesOwnOrder_IsReadAndWrittenBack_AndAStageWithoutOneWritesNone()
    {
        // Given
        IReadOnlyList<DesignIntent> intent =
        [
            new(Dev.Id, ["default"]),
            new(Prod.Id, ["eu-north", "eu-west", "us-east"], [["eu-west", "us-east"], ["eu-north"]])
        ];

        // When
        var design = DeliveryDesign.Read(Stages, [Dev, Prod], intent, null, null)!;
        var written = design.Intent();

        // Then
        Assert.IsNull(written.Single(entry => entry.EnvironmentId == Dev.Id).Rounds);
        var rounds = written.Single(entry => entry.EnvironmentId == Prod.Id).Rounds!;
        Assert.AreSequenceEqual(["eu-west", "us-east"], [.. rounds[0]]);
        Assert.AreSequenceEqual(["eu-north"], [.. rounds[1]]);
    }

    // Why: changing a stage's slots must not throw its order away nor reorder what the author set: a slot taken away
    // leaves its round and one added goes last, as the server fits it.
    [TestMethod]
    public void ChangingTheSlotsOfAStageWithItsOwnOrder_KeepsIt_AndPutsAnAddedSlotLast()
    {
        // Given
        var design = Pipeline();
        var prod = design.BoxOf(Prod.Id)!;
        design.SetSlots(prod, ["eu-north", "eu-west"]);
        design.SetRounds(prod, [["eu-west", "eu-north"]]);

        // When
        design.SetSlots(prod, ["eu-west", "us-east"]);

        // Then
        Assert.HasCount(2, prod.Rounds!);
        Assert.AreSequenceEqual(["eu-west"], [.. prod.Rounds![0]]);
        Assert.AreSequenceEqual(["us-east"], [.. prod.Rounds[1]]);
    }
}
