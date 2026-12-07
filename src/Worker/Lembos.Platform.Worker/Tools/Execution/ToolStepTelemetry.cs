using System.Diagnostics.Metrics;
using Lembos.Platform.Worker.Hosting;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// How long each step a tool works takes, and how it ends: what the Worker is doing, as a dashboard shows it.
/// </summary>
/// <remarks>
/// Temporal's own metrics count activities, and an activity is a whole half of a group: init, plan and apply in one. A
/// slow init and a slow apply look the same there. This counts each step on its own, by the fleet that ran it.
/// </remarks>
internal sealed class ToolStepTelemetry
{
    private readonly Histogram<double> _duration;

    public ToolStepTelemetry(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(ScheduledWorkTelemetry.MeterName);

        _duration = meter.CreateHistogram<double>(
            "lembos.tool.step.duration",
            unit: "s",
            description: "How long a step a tool worked took, from its start to its end, by fleet, step and outcome.",
            advice: new InstrumentAdvice<double>
            {
                // Steps run from a second to most of an hour, so the default buckets, which end at ten seconds,
                // would put every plan and apply in the last one.
                HistogramBucketBoundaries = [1, 2, 5, 10, 20, 30, 60, 120, 300, 600, 1200, 1800, 3600]
            });
    }

    /// <param name="fleet">The fleet that ran it: <c>module</c> or <c>helm</c>.</param>
    /// <param name="step">The step's key, such as <c>init</c>, <c>plan</c> or <c>apply</c>.</param>
    /// <param name="outcome"><c>succeeded</c>, <c>failed</c>, <c>cancelled</c> or <c>interrupted</c>.</param>
    public void Ended(string fleet, string step, string outcome, TimeSpan duration) =>
        _duration.Record(
            duration.TotalSeconds,
            new KeyValuePair<string, object?>("fleet", fleet),
            new KeyValuePair<string, object?>("step", step),
            new KeyValuePair<string, object?>("outcome", outcome));
}
