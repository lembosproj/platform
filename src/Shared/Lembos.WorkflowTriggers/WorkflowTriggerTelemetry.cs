using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// What the dispatcher reports about itself.
/// </summary>
/// <remarks>
/// Metrics rather than log lines, because this mechanism fails quietly by design. A trigger that cannot start
/// stays in the table, is retried forever, and is mentioned only in a log that nobody reads at three in the
/// morning. The <c>lembos.workflow_triggers.oldest_age_seconds</c> gauge makes that failure visible. A healthy
/// dispatcher keeps it at a few seconds. Both a stopped dispatcher and one that always fails let it grow.
/// <para>
/// The package emits metrics and does not alert. Thresholds belong to whoever operates the platform. A library
/// that set them would set them for every deployment at once.
/// </para>
/// </remarks>
public sealed class WorkflowTriggerTelemetry : IDisposable
{
    /// <summary>The meter that <c>AddWorkflowTriggers</c> subscribes the host to.</summary>
    public const string MeterName = "Lembos.WorkflowTriggers";

    /// <summary>The source dispatch spans are published on.</summary>
    public static readonly ActivitySource ActivitySource = new(MeterName);

    private readonly Meter _meter;
    private readonly Counter<long> _started;
    private readonly Counter<long> _failed;
    private readonly Histogram<int> _attempts;

    private volatile WorkflowTriggerSnapshotBox _snapshot = new(WorkflowTriggerSnapshot.Empty);

    public WorkflowTriggerTelemetry(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _started = _meter.CreateCounter<long>(
            "lembos.workflow_triggers.started",
            unit: "{trigger}",
            description: "Workflow starts accepted by Temporal.");

        _failed = _meter.CreateCounter<long>(
            "lembos.workflow_triggers.failed",
            unit: "{trigger}",
            description: "Workflow starts that failed and will be retried.");

        // A histogram rather than a max, because the two shapes it separates need different responses: many
        // triggers retried twice is Temporal having been briefly unreachable, and one trigger retried four
        // hundred times is a trigger that will never start.
        _attempts = _meter.CreateHistogram<int>(
            "lembos.workflow_triggers.attempts",
            unit: "{attempt}",
            description: "Attempts a trigger took before it started.");

        // Observed from the dispatcher's last pass rather than by querying on collection: a gauge that ran a
        // COUNT every time a collector scraped it would put the metrics pipeline's cadence on the database.
        _meter.CreateObservableGauge(
            "lembos.workflow_triggers.pending",
            () => _snapshot.Value.Pending,
            unit: "{trigger}",
            description: "Triggers owed but not yet started.");

        _meter.CreateObservableGauge(
            "lembos.workflow_triggers.oldest_age_seconds",
            () => _snapshot.Value.OldestPendingAge.TotalSeconds,
            unit: "s",
            description: "How long the oldest owed trigger has been waiting.");
    }

    internal void Observe(WorkflowTriggerSnapshot snapshot) => _snapshot = new WorkflowTriggerSnapshotBox(snapshot);

    internal void Started(WorkflowTrigger trigger)
    {
        _started.Add(1, new KeyValuePair<string, object?>("workflow.type", trigger.WorkflowType));
        _attempts.Record(trigger.Attempts, new KeyValuePair<string, object?>("workflow.type", trigger.WorkflowType));
    }

    internal void Failed(WorkflowTrigger trigger) =>
        _failed.Add(1, new KeyValuePair<string, object?>("workflow.type", trigger.WorkflowType));

    public void Dispose() => _meter.Dispose();

    /// <summary>A reference cell, so the struct snapshot is published atomically to the gauge callbacks.</summary>
    private sealed record WorkflowTriggerSnapshotBox(WorkflowTriggerSnapshot Value);
}
