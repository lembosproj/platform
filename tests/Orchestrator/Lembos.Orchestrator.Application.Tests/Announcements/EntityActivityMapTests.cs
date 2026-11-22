using Lembos.Core.Activity;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Announcements;

[TestClass]
public class EntityActivityMapTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    // Why: the events are the registration. An aggregate that raised nothing has nothing a page needs to
    // re-read on — a heartbeat observation that changes nothing must not move every page watching it.
    [TestMethod]
    public void AnAggregateThatRaisedNothing_AnnouncesNothing()
    {
        var group = new Group("quiet", null, null, null);
        group.ClearDomainEvents();

        Assert.IsNull(EntityActivityMap.For(group, EntityActivityMap.TrackedRow.Unchanged, Now));
    }

    // Why: a list hears about rows arriving through the change, which the change tracker knows and the
    // events do not — the same events are raised whether or not the row is new to this commit.
    [TestMethod]
    public void ANewRowIsCreated_AndAnExistingOneChanged()
    {
        var group = new Group("team", null, null, null);

        Assert.AreEqual(EntityChanges.Created, EntityActivityMap.For(group, EntityActivityMap.TrackedRow.New, Now)!.Change);
        Assert.AreEqual(EntityChanges.Changed, EntityActivityMap.For(group, EntityActivityMap.TrackedRow.Unchanged, Now)!.Change);
        Assert.AreEqual(EntityChanges.Deleted, EntityActivityMap.For(group, new EntityActivityMap.TrackedRow(false, true, false), Now)!.Change);
    }

    // Why: archived and restored are decided from what the aggregate says it is against what the tracker
    // says it was — one definition, the aggregate's own, rather than the name of whatever event it raised.
    [TestMethod]
    public void CrossingTheArchiveLine_IsArchivedOrRestored_AndStayingOnOneSideIsAChange()
    {
        var group = new Group("team", null, null, null);
        var actor = Guid.CreateVersion7();

        group.Archive(actor);
        Assert.AreEqual(EntityChanges.Archived, EntityActivityMap.For(group, new EntityActivityMap.TrackedRow(false, false, WasArchived: false), Now)!.Change);
        Assert.AreEqual(EntityChanges.Changed, EntityActivityMap.For(group, new EntityActivityMap.TrackedRow(false, false, WasArchived: true), Now)!.Change);

        group.Restore(actor);
        Assert.AreEqual(EntityChanges.Restored, EntityActivityMap.For(group, new EntityActivityMap.TrackedRow(false, false, WasArchived: true), Now)!.Change);
        Assert.AreEqual(EntityChanges.Changed, EntityActivityMap.For(group, new EntityActivityMap.TrackedRow(false, false, WasArchived: false), Now)!.Change);
    }

    // Why: a group's page lists what the group owns and the groups under it, so a child moving under it
    // has to reach it — and the group is never its own parent, or a page would hear one change twice.
    [TestMethod]
    public void AGroupIsAnnouncedOnItsParent_AndNeverOnItself()
    {
        var parent = Guid.CreateVersion7();
        var group = new Group("child", null, parent, null);

        var announced = EntityActivityMap.For(group, EntityActivityMap.TrackedRow.New, Now)!;

        Assert.AreSequenceEqual([parent], announced.Parents);
    }

    // Why: the version is the concurrency token after the commit, which a new aggregate carries from its
    // constructor. A page shown version one that hears version one has nothing to read.
    [TestMethod]
    public void TheVersionIsTheConcurrencyToken()
    {
        var group = new Group("team", null, null, null);

        Assert.AreEqual(group.ConcurrencyToken, EntityActivityMap.For(group, EntityActivityMap.TrackedRow.New, Now)!.ConcurrencyToken);
    }

    private static EntityRef Artifact() => EntityRef.To(InfrastructureEntityTypes.Artifact, Guid.CreateVersion7());

    private static EntityRef SpecVersion() => EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());
}
