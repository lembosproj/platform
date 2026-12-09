using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Cordoning, uncordoning and draining a slot, and what a slot's drain takes before a version may stop declaring it.
/// The state is the slot instance's: it builds nothing, so changing it publishes no version and starts no release.
/// </summary>
[TestClass]
public class SlotStateTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>
    /// An environment with two named slots, each realised: <c>us</c>, where the scenario's component stands, and
    /// <c>eu</c> beside it, so <c>us</c> can be cordoned or drained without leaving nowhere schedulable.
    /// </summary>
    private async Task<DeliveryScenario> SeedWithSecondSlotAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");

        var version = scenario.Environment.PublishNewVersion(
            "1.1.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false,
            [new SlotDefinition(scenario.SlotName, null), new SlotDefinition("eu", null)],
            null, null, "a second slot", scenario.ActorId);

        _database.Context.SlotInstances.Add(new SlotInstance(
            scenario.Environment.ToRef(), "eu", EnvironmentDesiredState.For(version, version.FindSlot("eu")!),
            scenario.OwnerId, scenario.ActorId));

        await _database.Context.SaveChangesAsync();
        return scenario;
    }

    private async Task ChangeStateAsync(DeliveryScenario scenario, SlotStatus state, string? slotName = null, string? reason = null)
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);
        var instances = new EnvironmentInstanceRepository(writing);
        var principal = new TestPrincipal(scenario.ActorId);
        var slot = slotName ?? scenario.SlotName;

        _ = state switch
        {
            SlotStatus.Cordoned => await new CordonSlotCommandHandler(environments, instances, principal, new TestOwnershipGuard())
                .Handle(new CordonSlotCommand(scenario.Environment.Id, slot, reason), CancellationToken.None),
            SlotStatus.Draining => await Drain(writing, scenario, TimeProvider.System)
                .Handle(new DrainSlotCommand(scenario.Environment.Id, slot, Reason: reason), CancellationToken.None),
            _ => await new UncordonSlotCommandHandler(
                    environments, instances, new GroupExecutionRepository(writing), principal, new TestOwnershipGuard())
                .Handle(new UncordonSlotCommand(scenario.Environment.Id, slot), CancellationToken.None)
        };

        await writing.SaveChangesAsync();
    }

    private async Task<SlotInstance> SlotAsync(DeliveryScenario scenario, string? slotName = null)
    {
        await using var reading = _database.NewContext();
        return (await new EnvironmentInstanceRepository(reading).GetForSlotAsync(
            scenario.Environment.Id, slotName ?? scenario.SlotName))!;
    }

    private async Task<SlotDrainPlanModel> DrainPlanAsync(
        DeliveryScenario scenario, TimeProvider? clock = null, bool reaches = true)
    {
        await using var reading = _database.NewContext();

        return await new GetSlotDrainPlanQueryHandler(
                new EnvironmentRepository(reading),
                new WorkloadInstanceRepository(reading),
                new InstanceSpecRepository(reading),
                new ComponentRepository(reading),
                new ResourceRepository(reading),
                new EnvironmentInstanceRepository(reading),
                new GroupExecutionRepository(reading),
                new TestOwnershipGuard(reaches),
                clock ?? TimeProvider.System)
            .Handle(new GetSlotDrainPlanQuery(scenario.Environment.Id, scenario.SlotName), CancellationToken.None);
    }

    private static DrainSlotCommandHandler Drain(OrchestratorDbContext context, DeliveryScenario scenario, TimeProvider clock) =>
        new(new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new GroupExecutionRepository(context),
            new InstanceWorkflowStarter(
                new WorkflowRepository(context), new GroupExecutionRepository(context),
                DeliveryScenario.PolicyCheck(context)),
            new TestPrincipal(scenario.ActorId),
            new TestOwnershipGuard(),
            clock);

    private async Task<Guid> DrainAsync(
        DeliveryScenario scenario, DateTimeOffset? deadline, TimeProvider? clock = null, bool keepSlot = false)
    {
        await using var writing = _database.NewContext();

        var id = await Drain(writing, scenario, clock ?? TimeProvider.System)
            .Handle(
                new DrainSlotCommand(scenario.Environment.Id, scenario.SlotName, Deadline: deadline, KeepSlot: keepSlot),
                CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>A clock set by the test, so a deadline can be ahead when the drain is published and behind when the plan is read.</summary>
    private sealed class ClockAt(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<Guid> PublishOnlyEuAsync(DeliveryScenario scenario) => PublishSlotsAsync(scenario, "eu");

    private async Task<Guid> PublishSlotsAsync(DeliveryScenario scenario, params string[] slotNames)
    {
        // Published through the command, which refuses a version built from no environment blueprint.
        var zone = TestData.Blueprint(
            scenario.OwnerId, scenario.ActorId, "landing-zone", BlueprintType.Environment, BlueprintToolType.Terraform);
        var blueprintVersion = zone.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", scenario.ActorId);
        _database.Context.Blueprints.Add(zone);
        await _database.Context.SaveChangesAsync();

        await using var writing = _database.NewContext();

        var id = await new PublishEnvironmentVersionCommandHandler(
                new EnvironmentRepository(writing),
                new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new BlueprintRepository(writing),
                new ExecutionTargetRepository(writing),
                new TestPrincipal(scenario.ActorId),
                new TestOwnershipGuard())
            .Handle(
                new PublishEnvironmentVersionCommand(
                    scenario.Environment.Id, "2.0.0", [new TargetEntryDto(scenario.ExecutionTarget.Id)],
                    BlueprintVersionId: blueprintVersion.Id,
                    Slots: [.. slotNames.Select(name => new SlotDefinitionInput(name))]),
                CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    // Why: the deadline is the owners' notice and is written on the slot's instance. A mapping that dropped it would
    // take a drain with a date and read back one without.
    [TestMethod]
    public async Task DrainingWithADeadline_ReadsBackOnTheInstanceAndItsPlan()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var deadline = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        await DrainAsync(scenario, deadline, new ClockAt(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));

        var slot = await SlotAsync(scenario);
        Assert.AreEqual(SlotStatus.Draining, slot.State);
        Assert.AreEqual(deadline, slot.DrainingUntil);

        var plan = await DrainPlanAsync(scenario, new ClockAt(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero)));
        Assert.AreEqual(deadline, plan.Deadline);
        Assert.IsFalse(plan.IsOverdue);
    }

    // Why: past the deadline the platform removes nothing. The plan says the date has passed and leaves the
    // occupant where it is, which is what the owners of what stands there are told to rely on.
    [TestMethod]
    public async Task APassedDeadline_ReadsAsOverdue_AndRemovesNothing()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var deadline = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await DrainAsync(scenario, deadline, new ClockAt(deadline.AddDays(-30)));

        var plan = await DrainPlanAsync(scenario, new ClockAt(deadline.AddDays(1)));

        Assert.IsTrue(plan.IsOverdue);
        Assert.IsFalse(plan.IsEmpty);
        Assert.AreEqual(scenario.Placement.Id, plan.Occupants.Single().WorkloadInstanceId);

        await using var reading = _database.NewContext();
        var placement = (await new WorkloadInstanceRepository(reading).GetAsync(scenario.Placement.Id))!;
        Assert.AreEqual(scenario.Placement.Lifecycle, placement.Lifecycle);
    }

    // Why: the deadline is the owners' notice. Once it has passed, what still stands is marked overdue and its owners are
    // told, once; a trigger left from a deadline that has since moved, or one run early, says nothing.
    [TestMethod]
    public async Task APassedDeadline_MarksWhatStillStandsOverdue_OnlyForTheDeadlineInForce()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var deadline = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await DrainAsync(scenario, deadline, new ClockAt(deadline.AddDays(-30)));

        await MarkOverdueAsync(scenario, deadline.AddDays(-7), new ClockAt(deadline.AddDays(1)));
        await MarkOverdueAsync(scenario, deadline, new ClockAt(deadline.AddMinutes(-1)));
        Assert.AreEqual(0, await OverdueMarksAsync());

        await MarkOverdueAsync(scenario, deadline, new ClockAt(deadline.AddDays(1)));
        Assert.AreEqual(1, await OverdueMarksAsync());
    }

    private async Task MarkOverdueAsync(DeliveryScenario scenario, DateTimeOffset deadline, TimeProvider clock)
    {
        await using var writing = _database.NewContext();

        await new MarkDrainOverdueCommandHandler(
                new EnvironmentInstanceRepository(writing), new WorkloadInstanceRepository(writing), clock)
            .Handle(new MarkDrainOverdueCommand(scenario.SlotInstance.Id, deadline), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<int> OverdueMarksAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.AuditLog.CountAsync(entry => entry.EventName == "instance-drain-overdue");
    }

    // Why: a deadline already behind us would publish a slot overdue from its first second, which tells the
    // owners nothing about when they were meant to be gone.
    [TestMethod]
    public async Task DrainingWithADeadlineBehindNow_IsRefused()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var now = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => DrainAsync(scenario, now.AddDays(-1), new ClockAt(now)));

        Assert.Contains("ahead of now", error.Message);
    }

    // Why: draining again is how a deadline is given or moved: the drain already waiting goes on, with the new date, and
    // no second drain is made. The slot is the instance's to mark, so no version is published and no release starts.
    [TestMethod]
    public async Task DrainingAgain_SetsOrMovesTheDeadline_AndPublishesNoVersion()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var clock = new ClockAt(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var deadline = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        var drainId = await DrainAsync(scenario, null, clock);
        Assert.AreEqual(drainId, await DrainAsync(scenario, deadline, clock));
        Assert.AreEqual(drainId, await DrainAsync(scenario, deadline, clock));

        Assert.AreEqual(deadline, (await SlotAsync(scenario)).DrainingUntil);

        await using var reading = _database.NewContext();
        var environment = (await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id))!;
        Assert.AreEqual("1.1.0", environment.EffectiveVersion!.VersionTag);
    }

    // Why: the act on a row is its owner's, and offered only where the reader reaches the placement — what the
    // command would accept, so the page offers only that. The drain that holds the slot is named, so the page opens it.
    [TestMethod]
    public async Task TheDrainPlan_SaysWhoMayTearDown_AndWhichDrainHoldsTheSlot()
    {
        var scenario = await SeedWithSecondSlotAsync();
        var drainId = await DrainAsync(scenario, null);

        var owner = await DrainPlanAsync(scenario);
        var stranger = await DrainPlanAsync(scenario, reaches: false);

        Assert.IsTrue(owner.Occupants.Single().CanTearDown);
        Assert.AreEqual(scenario.OwnerId, owner.Occupants.Single().OwnerId);
        Assert.IsFalse(stranger.Occupants.Single().CanTearDown);
        Assert.AreEqual(scenario.SlotInstance.Id, owner.EnvironmentInstanceId);
        Assert.AreEqual(drainId, owner.DrainWorkflowId);
    }

    // Why: cordoning during an incident must take effect without a release. Before, it published a version, and the
    // release every publish starts planned each slot again to build nothing. A mapping that dropped the state would
    // read back a slot that was schedulable all along.
    [TestMethod]
    public async Task CordoningASlot_PublishesNoVersion_AndReadsBackOnTheInstance()
    {
        var scenario = await SeedWithSecondSlotAsync();

        await ChangeStateAsync(scenario, SlotStatus.Cordoned, reason: "Paging storm.");

        var slot = await SlotAsync(scenario);
        Assert.AreEqual(SlotStatus.Cordoned, slot.State);
        Assert.AreEqual("Paging storm.", slot.StateReason);

        await using var reading = _database.NewContext();
        var environment = await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id);
        Assert.AreEqual("1.1.0", environment!.EffectiveVersion!.VersionTag);
    }

    // Why: an environment with nowhere schedulable is valid and can receive nothing, which reads as available right up
    // until something is refused. Taking the last slot out of service is archiving the environment.
    [TestMethod]
    public async Task CordoningTheLastSchedulableSlot_IsRefused()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Cordoned, slotName: "eu");

        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => ChangeStateAsync(scenario, SlotStatus.Draining));

        Assert.Contains("at least one slot schedulable", error.Message);
    }

    // Why: holding stops new placements, not keeping what is there current. A rollout to what already
    // stands in a held slot is still wanted; a new placement is not.
    [TestMethod]
    public async Task ACordonedSlot_TakesRolloutsAndRefusesNewWork()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Cordoned);

        await using var reading = _database.NewContext();
        var environment = (await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id))!;
        var instance = (await new EnvironmentInstanceRepository(reading).GetForSlotAsync(
            scenario.Environment.Id, scenario.SlotName))!;

        Assert.IsTrue(SlotAdmission.TakesRollouts(environment, instance));
        Assert.IsFalse(SlotAdmission.AcceptsNewWork(environment, instance));
        Assert.Contains("is cordoned", SlotAdmission.WhyNotSchedulable(environment, instance));
    }

    // Why: a draining slot is being emptied, and a new build there would undo the drain.
    [TestMethod]
    public async Task ADrainingSlot_TakesNoRollouts()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Draining);

        await using var reading = _database.NewContext();
        var environment = (await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id))!;
        var instance = (await new EnvironmentInstanceRepository(reading).GetForSlotAsync(
            scenario.Environment.Id, scenario.SlotName))!;

        Assert.IsFalse(SlotAdmission.TakesRollouts(environment, instance));
    }

    // Why: a component placed by hand has no intent to say where else it should run, so moving it is a
    // decision the platform cannot take — the drain waits on somebody, and the plan says so.
    [TestMethod]
    public async Task TheDrainPlan_NamesAHandPlacedComponent_AsBlocking()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Draining);

        var plan = await DrainPlanAsync(scenario);

        Assert.AreEqual(SlotStatus.Draining, plan.SlotStatus);
        Assert.IsFalse(plan.IsEmpty);
        Assert.IsTrue(plan.IsBlocked);

        var occupant = plan.Occupants.Single();
        Assert.AreEqual(scenario.Placement.Id, occupant.WorkloadInstanceId);
        Assert.AreEqual(SlotOccupantAction.PlaceElsewhere, occupant.Action);
        Assert.AreEqual(scenario.Component.Name.ToString(), occupant.SubjectName);
    }

    // Why: removing a slot is two visible acts — drain it, then drop it once it is empty. Skipping the first is refused,
    // and so is dropping one something still stands in.
    [TestMethod]
    public async Task DroppingASlotThatIsNotDraining_IsRefused()
    {
        var scenario = await SeedWithSecondSlotAsync();

        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PublishOnlyEuAsync(scenario));

        Assert.Contains($"'{scenario.SlotName}', which is not draining", error.Message);
        Assert.Contains("Drain a slot first", error.Message);
    }
    [TestMethod]
    public async Task DroppingADrainingSlotSomethingStandsIn_IsRefused()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Draining);

        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PublishOnlyEuAsync(scenario));

        Assert.Contains($"'{scenario.SlotName}' (1 instance)", error.Message);
    }

    [TestMethod]
    public async Task DroppingADrainedAndEmptySlot_IsAllowed()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Draining);

        scenario.Placement.StartTerminating("moved to eu", scenario.ActorId);
        scenario.Placement.CompleteTermination(scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        Assert.IsTrue((await DrainPlanAsync(scenario)).IsEmpty);

        var versionId = await PublishOnlyEuAsync(scenario);

        await using var reading = _database.NewContext();
        var environment = await reading.Environments.Include(e => e.Versions)
            .SingleAsync(e => e.Id == scenario.Environment.Id);

        Assert.AreEqual(versionId, environment.EffectiveVersion!.Id);
        Assert.IsNull(environment.EffectiveVersion.FindSlot(scenario.SlotName));
    }

    // Why: the rollout a publish queues plans each realised slot, so a slot a version adds has to be
    // realised by the publish itself — before this, nothing did, and a new slot was never built.
    [TestMethod]
    public async Task PublishingAVersion_RealisesTheSlotsItAdds_BoundToTheirTarget()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Draining);

        scenario.Placement.StartTerminating("moved to eu", scenario.ActorId);
        scenario.Placement.CompleteTermination(scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        await PublishSlotsAsync(scenario, "eu", "ap");

        await using var reading = _database.NewContext();
        var ap = await new EnvironmentInstanceRepository(reading).GetForSlotAsync(scenario.Environment.Id, "ap");

        Assert.IsNotNull(ap);
        Assert.IsTrue(ap.IsBoundTo(scenario.ExecutionTarget.ToRef()));
    }

    // Why: a cordon is lifted the same way it was put on — one act on the slot.
    [TestMethod]
    public async Task UncordoningACordonedSlot_ReturnsItToSchedulable()
    {
        var scenario = await SeedWithSecondSlotAsync();
        await ChangeStateAsync(scenario, SlotStatus.Cordoned);
        await ChangeStateAsync(scenario, SlotStatus.Schedulable);

        Assert.AreEqual(SlotStatus.Schedulable, (await SlotAsync(scenario)).State);
    }

    // Why: subdividing an environment is the named slots arriving beside the default. Publishing drains the default's
    // instance in the same save, so nothing new lands there while what stands in it moves, and a later version can
    // drop it once it is empty.
    [TestMethod]
    public async Task SubdividingAnEnvironment_DrainsItsDefaultSlot()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Assert.AreEqual(SlotDefinition.DefaultSlotName, scenario.SlotName);

        await PublishSlotsAsync(scenario, SlotDefinition.DefaultSlotName, "eu", "us");

        var slot = await SlotAsync(scenario);
        Assert.AreEqual(SlotStatus.Draining, slot.State);
        Assert.IsTrue((await SlotAsync(scenario, "eu")).IsSchedulable);
    }
}
