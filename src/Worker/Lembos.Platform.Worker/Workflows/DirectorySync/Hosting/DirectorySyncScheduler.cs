using Lembos.Core.Organization;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.ServiceDefaults.Temporal;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;

/// <summary>
/// Registers the recurring directory sync with Temporal.
/// </summary>
/// <remarks>
/// Every start tries to create the schedule and leaves an existing one alone. So a deployment never changes the
/// interval or the thresholds without anyone noticing: the interval is also how long a departure takes to apply.
/// </remarks>
internal sealed class DirectorySyncScheduler(
    ITemporalClient client,
    DirectorySyncScheduleConfig options,
    DeprovisioningGuardConfig guard,
    UserManagementConfig userManagement,
    string taskQueue,
    bool directoryConfigured,
    ILogger<DirectorySyncScheduler> logger) : IHostedService
{
    internal const string ScheduleId = "directory-sync";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Nothing is created when this host was started without Temporal — a startup test composing the
        // container, in practice. Creating a schedule dials the server, so without this the host fails to
        // start where it was only ever meant to be built.
        if (TemporalExtensions.IsTemporalWorkDisabled)
        {
            logger.LogInformation(
                "Temporal work is disabled for this host; the {ScheduleId} schedule was not created.",
                ScheduleId);
            return;
        }

        // Two conditions, and they fail differently.
        //
        // A platform that manages its own users must not run this at all: the sync's authority is the
        // directory's, and running it against a self-managed installation would archive every invited user as
        // a leaver on the first pass. That is the destructive misconfiguration, so it is checked first.
        if (!userManagement.IsDirectorySourced)
        {
            logger.LogInformation(
                "User management is {Mode}; the directory sync schedule was not created. This platform's "
                + "users are invited rather than sourced, and reconciling them against a directory would "
                + "read every one of them as a leaver.", userManagement.Mode);
            return;
        }

        // No directory configured means nothing to reconcile. Registering the schedule anyway would produce
        // a run every interval that fails on a missing source, turning an unconfigured deployment into a
        // stream of alerts about a feature nobody asked for.
        if (!directoryConfigured)
        {
            logger.LogWarning(
                "User management is directory-sourced but no directory is configured; the sync schedule was "
                + "not created and nobody will be onboarded.");
            return;
        }

        // The thresholds are baked into the schedule's argument rather than read by each run. That makes
        // changing them a deliberate act — the schedule is created once and left alone thereafter — and it
        // is what keeps a replayed run reaching the verdict already in its history.
        var request = new DirectorySyncRequest(options.Provider, guard);

        var schedule = new Schedule(
            Action: ScheduleActionStartWorkflow.Create(
                (DirectorySyncWorkflow workflow) => workflow.RunAsync(request),
                new WorkflowOptions(
                    id: DirectorySyncWorkflow.WorkflowIdFor(options.Provider),
                    // Handed in by the module that registered the worker, so the two cannot name different
                    // queues. Read separately from configuration, with the fallback spelled at each site, a
                    // change to one and not the other left a worker polling a queue nothing routes to and a
                    // schedule starting workflows nothing serves — two healthy processes, no errors, no sync.
                    taskQueue: taskQueue)),
            Spec: new ScheduleSpec
            {
                Intervals = [new ScheduleIntervalSpec(options.Interval)]
            })
        {
            // Skip rather than queue. A run that overlaps its predecessor would read the same roster twice
            // and race its own writes; falling behind is better than doubling up.
            Policy = new SchedulePolicy { Overlap = ScheduleOverlapPolicy.Skip }
        };

        try
        {
            await client.CreateScheduleAsync(ScheduleId, schedule);

            logger.LogInformation("Created the {ScheduleId} schedule, running every {Interval}.",
                ScheduleId, options.Interval);
        }
        catch (ScheduleAlreadyRunningException)
        {
            logger.LogInformation("The {ScheduleId} schedule already exists; leaving it as configured.",
                ScheduleId);
        }

        // Read once now, rather than an interval from now: a credential rotated or broken by this deployment is
        // checked by the run it starts, and a fresh install has its roster before anybody tries to sign in. Skipped by
        // the overlap policy when a run is already going.
        try
        {
            await client.GetScheduleHandle(ScheduleId).TriggerAsync();
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogWarning(failure, "The {ScheduleId} schedule could not be run at startup; it runs on its interval.",
                ScheduleId);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
