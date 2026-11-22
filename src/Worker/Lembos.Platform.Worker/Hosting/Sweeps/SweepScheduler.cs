using Lembos.ServiceDefaults.Temporal;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Hosting.Sweeps;

/// <summary>
/// One recurring sweep the Worker schedules: what it looks over, whether it runs at all, how often, and what it starts.
/// </summary>
/// <param name="ScheduleId">A stable id, so the schedule is created once and found again.</param>
/// <param name="Subject">
/// What it looks over, for the log lines that say whether it was scheduled: <c>step transcripts</c>,
/// <c>quiet group executions</c>.
/// </param>
/// <param name="Enabled">
/// Whether there is anything to schedule. A retention of zero, or a liveness threshold of zero, is off.
/// </param>
/// <param name="Policy">
/// What one run does, in a phrase that follows the subject: <c>kept longer than 90 days are removed</c>.
/// </param>
/// <param name="Start">The workflow a run of the schedule starts, on the queue it is given.</param>
internal sealed record Sweep(
    string ScheduleId,
    string Subject,
    bool Enabled,
    TimeSpan Interval,
    string Policy,
    Func<string, ScheduleActionStartWorkflow> Start);

/// <summary>
/// Registers one recurring sweep with Temporal, such as transcript or audit retention (ADR013, ADR003), group liveness
/// (ADR012) or drift (ADR005).
/// </summary>
/// <remarks>
/// A Temporal schedule, not a timer, because a timer would stop with the process, run once per replica and leave no
/// record of whether a sweep ran. The schedule is created only when the sweep is on, and left alone once it exists.
/// A sweep turned off later keeps its schedule and its runs find nothing to do, because the far side of each call
/// decides what is due.
/// </remarks>
internal sealed class SweepScheduler(
    ITemporalClient client,
    Sweep sweep,
    string taskQueue,
    ILogger<SweepScheduler> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Nothing is created when this host was started without Temporal — a startup test composing the container.
        if (TemporalExtensions.IsTemporalWorkDisabled)
        {
            logger.LogInformation(
                "Temporal work is disabled for this host; the {ScheduleId} schedule was not created.", sweep.ScheduleId);
            return;
        }

        if (!sweep.Enabled)
        {
            logger.LogInformation(
                "The sweep of {Subject} is off; no {ScheduleId} schedule was created.", sweep.Subject, sweep.ScheduleId);
            return;
        }

        var schedule = new Schedule(
            Action: sweep.Start(taskQueue),
            Spec: new ScheduleSpec
            {
                Intervals = [new ScheduleIntervalSpec(sweep.Interval)]
            })
        {
            // A sweep still going when the next is due is a long backlog being worked through; a second one would
            // ask for the same items.
            Policy = new SchedulePolicy { Overlap = ScheduleOverlapPolicy.Skip }
        };

        try
        {
            await client.CreateScheduleAsync(sweep.ScheduleId, schedule);
            logger.LogInformation(
                "Created the {ScheduleId} schedule: every {Interval}, {Subject} {Policy}.",
                sweep.ScheduleId, sweep.Interval, sweep.Subject, sweep.Policy);
        }
        catch (ScheduleAlreadyRunningException)
        {
            logger.LogInformation("The {ScheduleId} schedule already exists; leaving it as configured.", sweep.ScheduleId);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
