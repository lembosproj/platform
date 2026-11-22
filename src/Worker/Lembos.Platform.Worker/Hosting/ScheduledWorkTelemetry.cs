using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Lembos.Platform.Worker.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;
using Lembos.Platform.Worker.Workflows.Drift;
using Lembos.Platform.Worker.Workflows.Liveness;
using Lembos.Platform.Worker.Workflows.Retention;
using Lembos.Platform.Worker.Workflows.Webhooks;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>
/// What the Worker's scheduled work reports about itself: the directory sync and the sweeps.
/// </summary>
/// <remarks>
/// A scheduled run that fails says so only in a log, and the next run is minutes or an hour away. The failure counters
/// make each failed run visible, and the last-success age shows a schedule that stopped running at all.
/// <para>
/// A sync whose deprovisioning guard refused ends without failing, and counts as a failure with outcome
/// <c>refused</c>: it stopped before it archived anybody or reconciled anybody it already knew.
/// </para>
/// <para>
/// The metrics are per pod, because only the pod that ran a workflow sees how it ended. The age appears once a pod has
/// seen a run succeed, so a rule takes the smallest age across pods. The counters are observed, so every series exists
/// at zero from the first export and a first failure is an increase a rule can see. This class emits and does not
/// alert.
/// </para>
/// </remarks>
internal sealed class ScheduledWorkTelemetry : IDisposable
{
    public const string MeterName = "Lembos.Platform.Worker";

    private static readonly string[] Sweeps =
    [
        TranscriptRetentionWorkflow.ScheduleId, AuditRetentionWorkflow.ScheduleId,
        DriftCheckRetentionWorkflow.ScheduleId, GroupLivenessWorkflow.ScheduleId, WebhookRetentionWorkflow.ScheduleId,
        DriftSweepWorkflow.ScheduleId
    ];

    private readonly Meter _meter;
    private readonly TimeProvider _clock;

    private readonly ConcurrentDictionary<string, long> _syncFailures = new(StringComparer.Ordinal)
    {
        ["failed"] = 0,
        ["refused"] = 0
    };

    private readonly ConcurrentDictionary<string, long> _sweepFailures =
        new(Sweeps.Select(sweep => KeyValuePair.Create(sweep, 0L)), StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSuccess = new(StringComparer.Ordinal);

    public ScheduledWorkTelemetry(IMeterFactory meterFactory, TimeProvider clock)
    {
        _meter = meterFactory.Create(MeterName);
        _clock = clock;

        _meter.CreateObservableCounter(
            "lembos.directory_sync.failures",
            () => Counts(_syncFailures, "outcome"),
            unit: "{run}",
            description: "Directory syncs that failed, or whose guard refused to archive anybody.");

        _meter.CreateObservableGauge(
            "lembos.directory_sync.last_success_age_seconds",
            SyncAge,
            unit: "s",
            description: "How long ago this pod last saw a directory sync succeed.");

        _meter.CreateObservableCounter(
            "lembos.sweeps.failures",
            () => Counts(_sweepFailures, "sweep"),
            unit: "{run}",
            description: "Retention, group liveness and drift sweeps that failed.");

        _meter.CreateObservableGauge(
            "lembos.sweeps.last_success_age_seconds",
            SweepAges,
            unit: "s",
            description: "How long ago this pod last saw each sweep succeed.");
    }

    /// <summary>A workflow this pod ran returned <paramref name="result"/>.</summary>
    internal void Ended(object workflow, object? result)
    {
        if (workflow is DirectorySyncWorkflow && result is DirectorySyncResult { DeprovisioningRefused: true })
            Count(_syncFailures, "refused");
        else if (SubjectOf(workflow) is { } subject)
            _lastSuccess[subject] = _clock.GetUtcNow();
    }

    /// <summary>A workflow this pod ran threw out of its run method.</summary>
    internal void Failed(object workflow)
    {
        if (workflow is DirectorySyncWorkflow)
            Count(_syncFailures, "failed");
        else if (SubjectOf(workflow) is { } sweep)
            Count(_sweepFailures, sweep);
    }

    public void Dispose() => _meter.Dispose();

    /// <summary>The schedule a workflow runs for, or null for a workflow that no schedule starts.</summary>
    private static string? SubjectOf(object workflow) => workflow switch
    {
        DirectorySyncWorkflow => DirectorySyncScheduler.ScheduleId,
        TranscriptRetentionWorkflow => TranscriptRetentionWorkflow.ScheduleId,
        AuditRetentionWorkflow => AuditRetentionWorkflow.ScheduleId,
        DriftCheckRetentionWorkflow => DriftCheckRetentionWorkflow.ScheduleId,
        GroupLivenessWorkflow => GroupLivenessWorkflow.ScheduleId,
        WebhookRetentionWorkflow => WebhookRetentionWorkflow.ScheduleId,
        DriftSweepWorkflow => DriftSweepWorkflow.ScheduleId,
        _ => null
    };

    private static void Count(ConcurrentDictionary<string, long> counts, string key) =>
        counts.AddOrUpdate(key, 1, (_, count) => count + 1);

    private static IEnumerable<Measurement<long>> Counts(ConcurrentDictionary<string, long> counts, string tag) =>
        counts.Select(count => new Measurement<long>(count.Value, new KeyValuePair<string, object?>(tag, count.Key)));

    private IEnumerable<Measurement<double>> SyncAge()
    {
        if (_lastSuccess.TryGetValue(DirectorySyncScheduler.ScheduleId, out var at))
            yield return new Measurement<double>(AgeOf(at));
    }

    private IEnumerable<Measurement<double>> SweepAges() =>
        _lastSuccess
            .Where(last => last.Key != DirectorySyncScheduler.ScheduleId)
            .Select(last => new Measurement<double>(
                AgeOf(last.Value), new KeyValuePair<string, object?>("sweep", last.Key)));

    private double AgeOf(DateTimeOffset at) => (_clock.GetUtcNow() - at).TotalSeconds;
}
