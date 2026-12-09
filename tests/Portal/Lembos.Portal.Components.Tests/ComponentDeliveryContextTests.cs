using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Workspace.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How the component page reads its delivery: the band's figures, and where it has been placed.
/// </summary>
/// <remarks>
/// This was the component page's own private members, held still only by review. Out of the page it can be tested
/// against a delivery built to say exactly one thing.
/// </remarks>
[TestClass]
public class ComponentDeliveryContextTests
{
    // ── Building a delivery ──

    private static IGetComponentDelivery_Spec_Versions Version(string tag, bool effective = false) =>
        Stub.Of<IGetComponentDelivery_Spec_Versions>(new { Id = Guid.CreateVersion7(), VersionTag = tag, IsEffective = effective });

    private static IGetComponentDelivery_Spec Spec(params IGetComponentDelivery_Spec_Versions[] versions) =>
        Stub.Of<IGetComponentDelivery_Spec>(new { Versions = (IReadOnlyList<IGetComponentDelivery_Spec_Versions>)versions });

    private static IGetComponentDelivery_Instances_Nodes Instance(
        string slot,
        bool drifted = false,
        bool unobserved = false,
        bool outOfDate = false,
        bool mustLeave = false,
        bool overdue = false,
        string stage = "dev",
        Guid? environment = null,
        (Guid Id, string? Tag)? desired = null,
        (Guid Id, string? Tag)? running = null,
        StandingStatus? state = null) =>
        Stub.Of<IGetComponentDelivery_Instances_Nodes>(new
        {
            // As the server works it out, unless the test names one.
            Standing = Stub.Of<IGetComponentDelivery_Instances_Nodes_Standing>(new
            {
                Status = state ?? (drifted ? StandingStatus.Drifted
                    : outOfDate ? StandingStatus.OutOfDate
                    : unobserved ? StandingStatus.Unobserved
                    : StandingStatus.Current)
            }),
            Id = Guid.CreateVersion7(),
            EnvironmentId = environment ?? Guid.CreateVersion7(),
            Environment = Stub.Of<IGetComponentDelivery_Instances_Nodes_Environment>(new { QualifiedName = $"{stage}-env", Stage = stage }),
            SlotName = slot,
            HasDrifted = drifted,
            IsOutOfDate = outOfDate,
            AwaitingFirstObservation = unobserved,
            MustLeave = mustLeave || overdue,
            IsOverdue = overdue,
            Desired = Stub.Of<IGetComponentDelivery_Instances_Nodes_Desired>(new
            {
                ArtifactId = desired?.Id,
                Artifact = desired is { } pinned
                    ? Stub.Of<IGetComponentDelivery_Instances_Nodes_Desired_Artifact>(new { pinned.Id, pinned.Tag, Digest = "sha256:0123456789abcdef0123" })
                    : null
            }),
            Observed = Stub.Of<IGetComponentDelivery_Instances_Nodes_Observed>(new
            {
                ArtifactId = running?.Id,
                Artifact = running is { } ran
                    ? Stub.Of<IGetComponentDelivery_Instances_Nodes_Observed_Artifact>(new { ran.Id, ran.Tag, Digest = "sha256:fedcba9876543210fedc" })
                    : null
            })
        });

    private static IGetComponentDelivery_Stages Stage(string value, int order) =>
        Stub.Of<IGetComponentDelivery_Stages>(new { Value = value, Order = order });

    private static ComponentDeliveryContext Delivery(
        IGetComponentDelivery_Spec? spec = null,
        IReadOnlyList<IGetComponentDelivery_Instances_Nodes>? instances = null,
        IReadOnlyList<IGetComponentDelivery_Admitted>? admitted = null,
        IReadOnlyList<IGetComponentDelivery_Stages>? stages = null)
    {
        var component = Stub.Of<IGetComponent_Component>(new
        {
            Blueprint = Stub.Of<IGetComponent_Component_Blueprint>(new
            {
                Versions = (IReadOnlyList<IGetComponent_Component_Blueprint_Versions>)[]
            })
        });

        return new ComponentDeliveryContext(component, spec, instances ?? [], admitted ?? [], stages ?? []);
    }

    // ── The spec figure ──

    // Why: no spec and a spec of drafts have different next steps, so they are said differently.
    [TestMethod]
    public void TheSpecFigure_TellsNoSpecFromNothingPublished()
    {
        Assert.AreEqual("none yet", Delivery().SpecFigure);
        Assert.AreEqual("nothing published", Delivery(Spec(Version("0.1.0"))).SpecFigure);
        Assert.AreEqual("1.0.0", Delivery(Spec(Version("0.1.0"), Version("1.0.0", effective: true))).SpecFigure);
    }

    // Why: the read store returns versions oldest first, and the rail reads newest first.
    [TestMethod]
    public void Versions_AreNewestFirst()
    {
        var delivery = Delivery(Spec(Version("1.0.0"), Version("1.1.0"), Version("2.0.0")));

        Assert.AreEqual("2.0.0,1.1.0,1.0.0", string.Join(",", delivery.SpecVersions.Select(version => version.VersionTag)));
    }

    // ── The placement figure ──

    // Why: drift is the only one of these that is a problem, so it is said before anything else.
    [TestMethod]
    public void ThePlacementNote_LeadsWithDrift()
    {
        var delivery = Delivery(instances: [Instance("a", drifted: true), Instance("b", unobserved: true)]);

        Assert.AreEqual("1 drifted", delivery.PlacedNote);
        Assert.AreEqual(Color.Warning, delivery.PlacedTone);
    }

    // Why: a placement past its drain's deadline means its owner is late — the server's reading. Said after the ones
    // still in time, or in their amber, the band would hide that a deadline has passed.
    [TestMethod]
    public void ThePlacementNote_LeadsWithAPlacementPastItsDrainsDeadline_InTheErrorColour()
    {
        var delivery = Delivery(instances: [Instance("a", mustLeave: true), Instance("b", overdue: true), Instance("c", drifted: true)]);

        Assert.AreEqual("1 past a drain's deadline", delivery.PlacedNote);
        Assert.AreEqual(Color.Error, delivery.PlacedTone);
        Assert.AreEqual(2, delivery.MustLeaveCount);
        Assert.AreEqual(1, delivery.OverdueCount);
    }

    // Why: a placement that must leave and is still in time is the owner's to move, not late. It keeps the amber.
    [TestMethod]
    public void APlacementThatMustLeave_InTime_IsSaidInAmber()
    {
        var delivery = Delivery(instances: [Instance("a", mustLeave: true)]);

        Assert.AreEqual("1 must leave a draining slot", delivery.PlacedNote);
        Assert.AreEqual(Color.Warning, delivery.PlacedTone);
    }

    // Why: one unobserved slot out of several is the ordinary case, not an exception worth a note.
    [TestMethod]
    public void NothingReported_IsSaidOnlyWhenTrueOfEverySlot()
    {
        Assert.IsNull(Delivery(instances: [Instance("a"), Instance("b", unobserved: true)]).PlacedNote);
        Assert.AreEqual("nothing reported yet",
            Delivery(instances: [Instance("a", unobserved: true), Instance("b", unobserved: true)]).PlacedNote);
    }

    [TestMethod]
    public void NotPlacedAnywhere_SaysAPlacementInstallsNothing()
    {
        var delivery = Delivery();

        Assert.AreEqual("nowhere", delivery.PlacedFigure);
        Assert.AreEqual("nothing is installed until a rollout", delivery.PlacedNote);
        Assert.AreEqual(Color.Default, delivery.PlacedTone);
    }

    // ── Where it is placed ──

    // Why: the Distribution tab reads in the same left-to-right as the path, which is the stage vocabulary's order.
    [TestMethod]
    public void Places_FollowThePromotionOrderTheServerDeclares()
    {
        var delivery = Delivery(
            instances: [Instance("a", stage: "prod"), Instance("b", stage: "dev"), Instance("c", stage: "staging")],
            stages: [Stage("dev", 1), Stage("staging", 2), Stage("prod", 3)]);

        var order = delivery.PlacesByEnvironment.Select(place => place.First().Environment!.Stage);

        Assert.AreEqual("dev,staging,prod", string.Join(",", order));
    }

    // Why: a stage the vocabulary does not know used to sort first, ahead of the whole known path, so an odd
    // environment led the tab. It waits at the end instead.
    [TestMethod]
    public void AStageTheServerDoesNotKnow_IsPlacedLast()
    {
        var delivery = Delivery(
            instances: [Instance("a", stage: "prod"), Instance("b", stage: "lab"), Instance("c", stage: "dev")],
            stages: [Stage("dev", 1), Stage("prod", 3)]);

        var order = delivery.PlacesByEnvironment.Select(place => place.First().Environment!.Stage);

        Assert.AreEqual("dev,prod,lab", string.Join(",", order));
    }

    // Why: colouring the ordinary case lights up a healthy component and the one wrong box stops standing out.
    [TestMethod]
    public void ASlotWithNoDrift_IsQuiet()
    {
        Assert.AreEqual("quiet", ComponentDeliveryContext.PlacementTone(Instance("a")));
        Assert.AreEqual("info", ComponentDeliveryContext.PlacementTone(Instance("a", unobserved: true)));
        Assert.AreEqual(
            "warning", ComponentDeliveryContext.PlacementTone(Instance("a", drifted: true, unobserved: true)));
    }

    // Why: out of date is work still to do — a release under way or one that did not finish — not a hand edit. Drawn in
    // amber it would read as drift; drift found by a check still wins, since that is the one to look into.
    [TestMethod]
    public void ASlotOutOfDate_IsInformation_AndDriftStillWins()
    {
        Assert.AreEqual("info", ComponentDeliveryContext.PlacementTone(Instance("a", outOfDate: true)));
        Assert.AreEqual("warning", ComponentDeliveryContext.PlacementTone(Instance("a", drifted: true, outOfDate: true)));
    }

    // Why: a torn-down placement drew in the ordinary colour beside one standing as asked, and one being built drew
    // nothing to show that work was under way.
    [TestMethod]
    public void ASlotTornDown_IsQuiet_AndOneBeingBuilt_IsInformation()
    {
        Assert.AreEqual("quiet", ComponentDeliveryContext.PlacementTone(Instance("a", state: StandingStatus.TornDown)));
        Assert.AreEqual("info", ComponentDeliveryContext.PlacementTone(Instance("a", state: StandingStatus.Creating)));
        Assert.AreEqual("warning", ComponentDeliveryContext.PlacementTone(Instance("a", state: StandingStatus.TearingDown)));
    }

    // Why: the artifact running is worth saying only when it disagrees, and unobserved is not disagreement. A build with
    // no tag is still named, by the start of its digest, or the note would say "running" and nothing.
    [TestMethod]
    public void ArtifactDrift_IsSaidOnlyWhenWhatRunsDisagrees()
    {
        (Guid, string?) wanted = (Guid.CreateVersion7(), "1.1.0");
        (Guid, string?) older = (Guid.CreateVersion7(), "1.0.9");
        (Guid, string?) untagged = (Guid.CreateVersion7(), null);

        Assert.IsNull(ComponentDeliveryContext.ArtifactDrift(Instance("a", desired: wanted, running: wanted)));
        Assert.IsNull(ComponentDeliveryContext.ArtifactDrift(Instance("a", desired: wanted, running: null)));
        Assert.AreEqual("1.0.9", ComponentDeliveryContext.ArtifactDrift(Instance("a", desired: wanted, running: older)));
        Assert.AreEqual("sha256:fedcba987654", ComponentDeliveryContext.ArtifactDrift(Instance("a", desired: wanted, running: untagged)));
    }

    // ── Naming things ──

    // Why: a version since removed is still worth naming as precisely as the page can.
    [TestMethod]
    public void AChartVersionThePageCannotResolve_IsNamedByItsId()
    {
        var gone = Guid.CreateVersion7();

        Assert.AreEqual(gone.ToString(), Delivery().BlueprintVersionTag(gone));
    }
}
