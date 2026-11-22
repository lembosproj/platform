using System.Diagnostics.Metrics;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.Drift;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Lembos.Platform.Worker.Workflows.Liveness;
using Lembos.Platform.Worker.Workflows.Retention;
using Lembos.Platform.Worker.Workflows.Webhooks;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// What the directory sync and the sweeps report about how their runs end — the numbers the chart's alerts read.
/// </summary>
[TestClass]
public sealed class ScheduledWorkTelemetryTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 26, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Harness(ScheduledWorkTelemetry Telemetry, ManualClock Clock, IMeterFactory Meters);

    /// <summary>One collection of the harness's instruments: name, and tag value where there is one, to the value.</summary>
    /// <remarks>By the meter factory, not the meter's name: every test's telemetry has a meter of that name.</remarks>
    private static Dictionary<string, double> Collect(Harness harness)
    {
        var measured = new Dictionary<string, double>();

        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Scope == harness.Meters)
                l.EnableMeasurementEvents(instrument);
        };

        void Record<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            var key = tags.Length == 0 ? instrument.Name : $"{instrument.Name}{{{tags[0].Value}}}";
            measured[key] = Convert.ToDouble(value);
        }

        listener.SetMeasurementEventCallback<long>(Record);
        listener.SetMeasurementEventCallback<double>(Record);
        listener.Start();
        listener.RecordObservableInstruments();

        return measured;
    }

    private static Harness Build()
    {
        var clock = new ManualClock();
        var meters = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

        return new Harness(new ScheduledWorkTelemetry(meters, clock), clock, meters);
    }

    private static DirectorySyncResult Synced(bool refused = false) => new(12, 1, 0, refused);

    // Why: a counter series that first appears at one is invisible to increase() — the rule sees no change, and the
    // first failed sync after a restart goes unannounced until a second one.
    [TestMethod]
    public void EveryFailureCounter_IsThereAtZero_BeforeAnythingHasRun()
    {
        var measured = Collect(Build());

        Assert.AreEqual(0, measured["lembos.directory_sync.failures{failed}"]);
        Assert.AreEqual(0, measured["lembos.directory_sync.failures{refused}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{audit-retention}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{transcript-retention}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{group-liveness}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{webhook-delivery-retention}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{drift-check-retention}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{drift-sweep}"]);
        Assert.IsFalse(measured.ContainsKey("lembos.directory_sync.last_success_age_seconds"),
            "No age before a success: a pod that has seen none has nothing to say about when the last one was.");
    }

    // Why: a sync whose guard refused ends without failing. Read as a success, a guard holding back every leaver for
    // a week would show as a healthy sync, and the people the directory removed would stay signed in.
    [TestMethod]
    public void ARefusedSync_IsAFailure_AndStartsNoAge()
    {
        var harness = Build();

        harness.Telemetry.Ended(new DirectorySyncWorkflow(), Synced(refused: true));
        harness.Telemetry.Failed(new DirectorySyncWorkflow());

        var measured = Collect(harness);
        Assert.AreEqual(1, measured["lembos.directory_sync.failures{refused}"]);
        Assert.AreEqual(1, measured["lembos.directory_sync.failures{failed}"]);
        Assert.IsFalse(measured.ContainsKey("lembos.directory_sync.last_success_age_seconds"));
    }

    // Why: the age is what makes a schedule that stopped running loud — no failure is ever counted for a run that
    // never starts.
    [TestMethod]
    public void ASuccess_StartsTheAge_WhichGrowsUntilTheNext()
    {
        var harness = Build();
        var (telemetry, clock) = (harness.Telemetry, harness.Clock);

        telemetry.Ended(new DirectorySyncWorkflow(), Synced());
        clock.Now += TimeSpan.FromMinutes(40);

        Assert.AreEqual(2400, Collect(harness)["lembos.directory_sync.last_success_age_seconds"]);

        telemetry.Ended(new DirectorySyncWorkflow(), Synced());

        Assert.AreEqual(0, Collect(harness)["lembos.directory_sync.last_success_age_seconds"]);
    }

    // Why: the three sweeps answer to different settings, so an alert has to say which one is failing.
    [TestMethod]
    public void EachSweep_IsReportedUnderItsOwnSchedule_AndNotAsTheSync()
    {
        var harness = Build();
        var (telemetry, clock) = (harness.Telemetry, harness.Clock);

        telemetry.Failed(new AuditRetentionWorkflow());
        telemetry.Ended(new GroupLivenessWorkflow(), 3);
        clock.Now += TimeSpan.FromMinutes(5);

        var measured = Collect(harness);
        Assert.AreEqual(1, measured["lembos.sweeps.failures{audit-retention}"]);
        Assert.AreEqual(0, measured["lembos.sweeps.failures{group-liveness}"]);
        Assert.AreEqual(300, measured["lembos.sweeps.last_success_age_seconds{group-liveness}"]);
        Assert.AreEqual(0, measured["lembos.directory_sync.failures{failed}"]);
        Assert.IsFalse(measured.ContainsKey("lembos.directory_sync.last_success_age_seconds"));
    }

    // Why: a sweep left out of the list is never reported. Its failures count nowhere and it has no age, so a drift
    // sweep that stopped running would look the same as one that never needed to run.
    [TestMethod]
    public void EveryScheduledSweep_IsReported()
    {
        var harness = Build();
        object[] sweeps =
        [
            new TranscriptRetentionWorkflow(), new AuditRetentionWorkflow(), new DriftCheckRetentionWorkflow(),
            new GroupLivenessWorkflow(), new WebhookRetentionWorkflow(), new DriftSweepWorkflow()
        ];

        foreach (var sweep in sweeps)
        {
            harness.Telemetry.Failed(sweep);
            harness.Telemetry.Ended(sweep, 0);
        }

        var measured = Collect(harness);
        Assert.AreEqual(sweeps.Length, measured.Count(m =>
            m.Key.StartsWith("lembos.sweeps.failures{", StringComparison.Ordinal) && m.Value == 1));
        Assert.AreEqual(sweeps.Length, measured.Keys.Count(key =>
            key.StartsWith("lembos.sweeps.last_success_age_seconds{", StringComparison.Ordinal)));
    }

    // Why: the interceptor sees every workflow on every queue. A group's half failing is the group's own business,
    // reported on the group, and must not read as scheduled work failing.
    [TestMethod]
    public void AWorkflowNoScheduleStarts_IsNotReported()
    {
        var harness = Build();

        harness.Telemetry.Failed(new InstanceStepGroupPlanWorkflow());
        harness.Telemetry.Ended(new InstanceStepGroupPlanWorkflow(), null);

        var measured = Collect(harness);
        Assert.IsTrue(measured.Where(m => m.Key.Contains("failures")).All(m => m.Value == 0));
        Assert.IsFalse(measured.Keys.Any(key => key.Contains("last_success_age")));
    }
}
