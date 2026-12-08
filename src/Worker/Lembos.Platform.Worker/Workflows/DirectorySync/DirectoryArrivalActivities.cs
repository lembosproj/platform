using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Client.Schedules;

namespace Lembos.Platform.Worker.Workflows.DirectorySync;

/// <summary>The steps of an arrival at sign-in, run as the Directory Synchronizer (ADR010).</summary>
internal sealed class DirectoryArrivalActivities(
    IOrchestratorInternalClient orchestrator,
    ITemporalClient temporal,
    ILogger<DirectoryArrivalActivities> logger)
{
    /// <summary>
    /// Records a member whose sign-in made their account, under the id Identity gave it (ADR007).
    /// </summary>
    /// <remarks>
    /// Sent with no roles, because the sign-in cannot speak for them. A newcomer starts with the default role, and
    /// somebody a read already registered keeps what that read conferred. The read this arrival asks for next brings
    /// the rest.
    /// </remarks>
    [Activity(DirectorySyncActivityNames.RegisterArrival)]
    public async Task RegisterArrivalAsync(DirectoryArrivalRequest request)
    {
        var registered = await orchestrator.RegisterUser.ExecuteAsync(
            new RegisterUserInput { Id = request.AccountId, Name = request.Name, Email = request.Email },
            ActivityExecutionContext.Current.CancellationToken);

        registered.EnsureNoErrors(data => data.RegisterUser);

        logger.LogInformation("Registered {AccountId}, who arrived at sign-in.", request.AccountId);
    }

    /// <summary>Runs the directory's read now, or once more after the one already running.</summary>
    /// <remarks>
    /// Through the schedule, so it is the same run with the same guard as every other. It waits behind a running read
    /// instead of being skipped like the schedule's own overlaps, because that read may have listed the group before
    /// this person joined it. Many arrivals at once wait for one more run, not one each.
    /// </remarks>
    [Activity(DirectorySyncActivityNames.RequestRead)]
    public async Task RequestReadAsync() =>
        await temporal.GetScheduleHandle(DirectorySyncScheduler.ScheduleId).TriggerAsync(
            new ScheduleTriggerOptions { Overlap = ScheduleOverlapPolicy.BufferOne });
}
