using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Temporalio.Worker.Tuning;

namespace Lembos.Platform.Worker.Tools.Execution.Capacity;

/// <summary>
/// Decides whether this worker takes another tool step (ADR012).
/// </summary>
/// <remarks>
/// <b>At the queue, not inside the activity.</b> Temporal reserves an activity slot before it polls. So a step held
/// here stays on the task queue, where it is visible as backlog, and backlog is what a fleet scales on. It does not
/// sit in an activity that holds a slot while it waits. One instance serves both execution queues, so the ceiling
/// belongs to the worker, not to each tool.
/// <para>
/// <b>Steps count. Polls do not.</b> A reservation is a poll until Temporal marks it used, and only steps count
/// against <see cref="WorkspaceConfig.MaxConcurrentSteps"/>. Each queue keeps one poll open while the worker is under
/// the ceiling. If polls counted as steps, an idle queue's poll would hold a slot for the whole of its long poll and
/// give it back only when the poll returned empty. At a ceiling of one, the other queue's steps would then wait
/// minutes on a worker that does nothing. The cost is one step over the ceiling when both queues' polls bring back a
/// task while the worker is one step short of the ceiling.
/// </para>
/// <para>
/// A poll is opened when the count is under the ceiling and the workspace volume has room for one more step, on top
/// of what the steps in flight and the open polls may still write. While a step is in flight, two more conditions
/// apply: the ramp delay since the last step started has passed, and the container's CPU and memory are under their
/// targets. With nothing in flight, only the disk check decides. So a worker on a host that is busy for other reasons
/// still makes progress, one step at a time.
/// </para>
/// </remarks>
internal sealed class ToolSlotSupplier(
    WorkspaceConfig workspace,
    CapacityConfig capacity,
    IResourceProbe probe,
    TimeProvider clock,
    ILogger<ToolSlotSupplier> logger) : CustomSlotSupplier
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _polling = new(StringComparer.Ordinal);
    private int _running;
    private DateTimeOffset _lastStart = DateTimeOffset.MinValue;

    /// <summary>How many tool steps this worker has in flight.</summary>
    public int Running
    {
        get
        {
            lock (_gate)
                return _running;
        }
    }

    /// <summary>Whether <paramref name="queue"/> has a poll open, waiting for a step.</summary>
    public bool IsPolling(string queue)
    {
        lock (_gate)
            return _polling.GetValueOrDefault(queue) > 0;
    }

    public override async Task<SlotPermit> ReserveSlotAsync(SlotReserveContext ctx, CancellationToken cancellationToken)
    {
        string? holding = null;

        while (true)
        {
            if (TryAdmit(ctx.TaskQueue, out var permit, out var reason))
            {
                if (holding is not null)
                    logger.LogInformation("Admitting a step on {Queue} after holding it: {Reason}", ctx.TaskQueue, holding);

                return permit;
            }

            // Once per reason rather than per poll, so a held step says why and a log is not five hundred
            // lines of the same sentence. A poller waiting behind its queue's open poll is not holding a step.
            if (reason is not null && reason != holding)
            {
                logger.LogInformation("Holding a step on {Queue}: {Reason}", ctx.TaskQueue, reason);
                holding = reason;
            }

            await Task.Delay(PollInterval, clock, cancellationToken);
        }
    }

    /// <remarks>
    /// An eager task arrives with the reservation, so it is a step from the start. It needs room under the ceiling,
    /// not a turn to poll.
    /// </remarks>
    public override SlotPermit? TryReserveSlot(SlotReserveContext ctx)
    {
        lock (_gate)
        {
            if (Hold() is not null)
                return null;

            Start();
            return new SlotPermit(new Reservation(ctx.TaskQueue) { IsRun = true });
        }
    }

    public override void MarkSlotUsed(SlotMarkUsedContext ctx)
    {
        var reservation = (Reservation)ctx.Permit.UserData!;

        lock (_gate)
        {
            if (reservation.IsRun)
                return;

            reservation.IsRun = true;
            _polling[reservation.Queue]--;
            Start();
        }
    }

    public override void ReleaseSlot(SlotReleaseContext ctx)
    {
        var reservation = (Reservation)ctx.Permit.UserData!;

        lock (_gate)
        {
            if (reservation.IsRun)
                _running = Math.Max(0, _running - 1);
            else
                _polling[reservation.Queue] = Math.Max(0, _polling.GetValueOrDefault(reservation.Queue) - 1);
        }
    }

    /// <summary>
    /// Decides whether to open a poll on <paramref name="queue"/>. It is a separate method so that a test can check
    /// it without a worker.
    /// </summary>
    /// <param name="reason">
    /// Why the poll is not opened. Null when the poll is opened, or when the queue already has its poll open.
    /// </param>
    internal bool TryAdmit(string queue, out SlotPermit permit, out string? reason)
    {
        permit = null!;

        lock (_gate)
        {
            if (_polling.GetValueOrDefault(queue) > 0)
            {
                reason = null;
                return false;
            }

            reason = Hold();
            if (reason is not null)
                return false;

            _polling[queue] = _polling.GetValueOrDefault(queue) + 1;
            permit = new SlotPermit(new Reservation(queue));
            return true;
        }
    }

    /// <summary>Why another step may not start now, or null where it may. Called under the gate.</summary>
    private string? Hold()
    {
        if (_running >= workspace.MaxConcurrentSteps)
            return $"{_running} of {workspace.MaxConcurrentSteps} steps are in flight.";

        var now = clock.GetUtcNow();

        if (_running > 0 && now - _lastStart < capacity.RampDelay)
            return $"a step started {(now - _lastStart).TotalSeconds:0.0}s ago and has not shown its cost yet.";

        var sample = probe.Sample();

        if (sample.FreeDiskBytes is { } free)
        {
            // What the steps in flight may still write comes off the free space first, and so does what each open
            // poll's step would; then this step needs its own reservation and the floor left over.
            var others = _running + _polling.Values.Sum();
            var committed = capacity.ReservedDiskPerStepBytes * others;
            var needed = capacity.MinimumFreeDiskBytes + capacity.ReservedDiskPerStepBytes;

            if (free - committed < needed)
            {
                return
                    $"the workspace volume has {Megabytes(free)} MiB free with {Megabytes(committed)} MiB "
                    + $"committed to {others} step(s); another needs {Megabytes(needed)} MiB.";
            }
        }

        if (_running > 0)
        {
            if (sample.CpuUsage >= capacity.TargetCpuUsage)
                return $"CPU is at {sample.CpuUsage:P0} of its quota, over the {capacity.TargetCpuUsage:P0} target.";

            if (sample.MemoryUsage >= capacity.TargetMemoryUsage)
                return $"memory is at {sample.MemoryUsage:P0} of its limit, over the {capacity.TargetMemoryUsage:P0} target.";
        }

        return null;
    }

    private void Start()
    {
        _running++;
        _lastStart = clock.GetUtcNow();
    }

    private static long Megabytes(long bytes) => bytes / (1024 * 1024);

    /// <summary>One reservation: the queue it polls for, and whether a task has arrived on it.</summary>
    private sealed class Reservation(string queue)
    {
        public string Queue { get; } = queue;

        public bool IsRun { get; set; }
    }
}
