using Lembos.Platform.Worker.Tools.Execution.Capacity;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Worker.Tuning;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Capacity;

/// <summary>
/// Whether this worker takes another tool step (ADR012): the decision alone, with the container's figures supplied.
/// </summary>
[TestClass]
public class ToolSlotSupplierTests
{
    private const long MiB = 1024 * 1024;

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeProbe : IResourceProbe
    {
        public ResourceSample Next { get; set; } = new(0.1, 0.2, 50_000 * MiB);

        public ResourceSample Sample() => Next;
    }

    private const string Terraform = "execution-terraform";
    private const string Helm = "execution-helm";

    private static readonly SlotReserveContext Context = new(SlotType.Activity, Terraform, "w", "b", false);

    private static (ToolSlotSupplier Supplier, ManualClock Clock, FakeProbe Probe) Build(
        int maxSteps = 4, int minimumFreeMiB = 1024, int reservedMiB = 512, double cpu = 0.8, double memory = 0.8)
    {
        var clock = new ManualClock();
        var probe = new FakeProbe();
        var supplier = new ToolSlotSupplier(
            new WorkspaceConfig { MaxConcurrentSteps = maxSteps },
            new CapacityConfig
            {
                TargetCpuUsage = cpu,
                TargetMemoryUsage = memory,
                MinimumFreeDiskMegabytes = minimumFreeMiB,
                ReservedDiskPerStepMegabytes = reservedMiB,
                RampDelay = TimeSpan.FromSeconds(2)
            },
            probe,
            clock,
            NullLogger<ToolSlotSupplier>.Instance);

        return (supplier, clock, probe);
    }

    private static void Release(ToolSlotSupplier supplier, SlotPermit permit) =>
        supplier.ReleaseSlot(new SlotReleaseContext(null!, permit));

    /// <summary>A poll opened on <paramref name="queue"/> that brings a task back: a step.</summary>
    private static SlotPermit Start(ToolSlotSupplier supplier, string queue)
    {
        Assert.IsTrue(supplier.TryAdmit(queue, out var permit, out var reason), reason);
        supplier.MarkSlotUsed(new SlotMarkUsedContext(new SlotInfo.ActivitySlotInfo("step"), permit));
        return permit;
    }

    // Why: a worker on a host that is busy for other reasons still has to make progress, one step at a time.
    // Held on CPU alone with nothing in flight, it would hold for ever and report nothing.
    [TestMethod]
    public void TheFirstStep_IsAdmittedWhateverTheCpuAndMemorySay()
    {
        var (supplier, _, probe) = Build();
        probe.Next = new ResourceSample(0.99, 0.99, 50_000 * MiB);

        Start(supplier, Terraform);

        Assert.AreEqual(1, supplier.Running);
    }

    // Why: the point of the targets. The count said four; the container says it cannot carry a second.
    [TestMethod]
    public void BeyondTheFirst_CpuOverTarget_Holds_AndSaysSo()
    {
        var (supplier, clock, probe) = Build();
        Start(supplier, Terraform);
        clock.Now += TimeSpan.FromSeconds(5);

        probe.Next = new ResourceSample(0.85, 0.2, 50_000 * MiB);
        Assert.IsFalse(supplier.TryAdmit(Helm, out _, out var reason));
        Assert.Contains("CPU", reason!);
        Assert.Contains("80 %", reason!.Replace(" ", " ").Replace("80%", "80 %"));

        probe.Next = new ResourceSample(0.2, 0.9, 50_000 * MiB);
        Assert.IsFalse(supplier.TryAdmit(Helm, out _, out reason));
        Assert.Contains("memory", reason!);
        Assert.AreEqual(1, supplier.Running);
    }

    // Why: a step started a moment ago has not started its tool, so a measurement taken at once would admit
    // the next on figures that do not include it — and the next, up to the ceiling.
    [TestMethod]
    public void WithinTheRampDelay_Holds_ThenAdmits()
    {
        var (supplier, clock, _) = Build();
        Start(supplier, Terraform);

        Assert.IsFalse(supplier.TryAdmit(Helm, out _, out var reason));
        Assert.Contains("has not shown its cost", reason!);

        clock.Now += TimeSpan.FromSeconds(2);
        Start(supplier, Helm);
        Assert.AreEqual(2, supplier.Running);
    }

    // Why: the ceiling is what makes exceeded targets safe — a step's cost is not known before it starts.
    [TestMethod]
    public void AtTheCeiling_NoPollOpens_AndAFinishedStepReopensIt()
    {
        var (supplier, clock, _) = Build(maxSteps: 2);
        var first = Start(supplier, Terraform);
        clock.Now += TimeSpan.FromSeconds(3);
        Start(supplier, Helm);
        clock.Now += TimeSpan.FromSeconds(3);

        Assert.IsFalse(supplier.TryAdmit(Terraform, out _, out var reason));
        Assert.Contains("2 of 2 steps", reason!);

        Release(supplier, first);
        Assert.IsTrue(supplier.TryAdmit(Terraform, out _, out _));
        Assert.AreEqual(1, supplier.Running);
    }

    // Why: the starvation this supplier had. Counted as a step, the terraform queue's idle poll held the only slot
    // of a one-step worker for its whole long poll and took it back each time it came home empty, so a Helm
    // source check waited minutes on a worker doing nothing.
    [TestMethod]
    public void AnIdleQueuesOpenPoll_DoesNotHoldTheOtherQueue()
    {
        var (supplier, _, _) = Build(maxSteps: 1);

        Assert.IsTrue(supplier.TryAdmit(Terraform, out var idle, out _));
        Assert.IsTrue(supplier.TryAdmit(Helm, out var check, out _));
        supplier.MarkSlotUsed(new SlotMarkUsedContext(new SlotInfo.ActivitySlotInfo("check"), check));

        Assert.AreEqual(1, supplier.Running);
        Assert.IsTrue(supplier.IsPolling(Terraform));

        Release(supplier, idle);
        Assert.IsFalse(supplier.IsPolling(Terraform));
        Assert.AreEqual(1, supplier.Running);
    }

    // Why: Temporal opens several pollers a queue. Each open poll may become a step, so a worker one short of its
    // ceiling with five open polls would start five; one a queue bounds the overshoot to the other queue's.
    [TestMethod]
    public void AQueue_KeepsOnePollOpen_AndTheOthersWaitWithoutAReason()
    {
        var (supplier, _, _) = Build();

        Assert.IsTrue(supplier.TryAdmit(Terraform, out var open, out _));
        Assert.IsFalse(supplier.TryAdmit(Terraform, out _, out var reason));
        Assert.IsNull(reason);

        Release(supplier, open);
        Assert.IsTrue(supplier.TryAdmit(Terraform, out _, out _));
    }

    // Why: a step that fills the volume fails every step beside it, so the floor holds even the first — a step
    // that cannot have its space is better held than started.
    [TestMethod]
    public void TheDiskFloor_HoldsEvenTheFirstStep()
    {
        var (supplier, _, probe) = Build(minimumFreeMiB: 1024, reservedMiB: 512);
        probe.Next = new ResourceSample(0, 0, 1500 * MiB);

        Assert.IsFalse(supplier.TryAdmit(Terraform, out _, out var reason));
        Assert.Contains("workspace volume", reason!);
        Assert.AreEqual(0, supplier.Running);
    }

    // Why: what the steps in flight may still write is not free space, even though the volume says it is — and
    // an open poll's step would write as much the moment its task arrives.
    [TestMethod]
    public void WhatStepsAndOpenPollsMayStillWrite_CountsAgainstFreeSpace()
    {
        var (supplier, _, probe) = Build(minimumFreeMiB: 0, reservedMiB: 512);
        probe.Next = new ResourceSample(0, 0, 1000 * MiB);

        Assert.IsTrue(supplier.TryAdmit(Terraform, out _, out _));

        Assert.IsFalse(supplier.TryAdmit(Helm, out _, out var reason));
        Assert.Contains("512 MiB committed to 1 step", reason!);
    }

    // Why: a volume that cannot be asked must not hold every step back for ever.
    [TestMethod]
    public void AnUnknownDisk_DoesNotHold()
    {
        var (supplier, _, probe) = Build();
        probe.Next = new ResourceSample(0, 0, null);

        Assert.IsTrue(supplier.TryAdmit(Terraform, out _, out _));
    }

    // Why: the Temporal-facing surface. A reservation that is admissible returns at once, a task arriving on it
    // makes it a step, and a release is one fewer — the whole contract the worker core relies on.
    [TestMethod]
    public async Task ReserveUseAndRelease_ThroughTheSupplierSurface()
    {
        var (supplier, _, _) = Build();

        var permit = await supplier.ReserveSlotAsync(Context, CancellationToken.None);
        Assert.IsTrue(supplier.IsPolling(Terraform));
        Assert.AreEqual(0, supplier.Running);

        supplier.MarkSlotUsed(new SlotMarkUsedContext(new SlotInfo.ActivitySlotInfo("step"), permit));
        Assert.IsFalse(supplier.IsPolling(Terraform));
        Assert.AreEqual(1, supplier.Running);

        // An eager task within the ramp delay is told no without blocking, which is the contract of the
        // synchronous surface.
        Assert.IsNull(supplier.TryReserveSlot(Context));
        Release(supplier, permit);
        Assert.AreEqual(0, supplier.Running);
    }

    // Why: an eager task is a step the moment it is reserved; marking it used afterwards must not count it twice,
    // or a one-step worker would believe itself full with nothing running.
    [TestMethod]
    public void AnEagerTask_IsOneStep_FromReservationToRelease()
    {
        var (supplier, _, _) = Build(maxSteps: 1);

        var permit = supplier.TryReserveSlot(Context);
        Assert.IsNotNull(permit);
        supplier.MarkSlotUsed(new SlotMarkUsedContext(new SlotInfo.ActivitySlotInfo("eager"), permit));
        Assert.AreEqual(1, supplier.Running);

        Release(supplier, permit);
        Assert.AreEqual(0, supplier.Running);
    }
}
