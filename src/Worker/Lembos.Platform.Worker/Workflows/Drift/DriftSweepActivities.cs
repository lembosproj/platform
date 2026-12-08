using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Drift;

/// <summary>
/// Asks the Orchestrator which placements are due a drift check, and has it start one at each, as the Drift Reconciler
/// (ADR005).
/// </summary>
internal sealed class DriftSweepActivities(
    IOrchestratorInternalClient orchestrator,
    ILogger<DriftSweepActivities> logger)
{
    internal const string ListDue = "drift-sweep-list-due";
    internal const string Start = "drift-sweep-start";

    [Activity(ListDue)]
    public async Task<IReadOnlyList<Guid>> ListDueAsync(int take)
    {
        var result = await orchestrator.GetDriftChecksDue.ExecuteAsync(take, ActivityExecutionContext.Current.CancellationToken);
        result.EnsureNoErrors();

        return [.. result.Data!.DriftChecksDue.Select(due => due.InstanceId)];
    }

    /// <summary>Starts a drift check at each placement and returns how many started.</summary>
    /// <remarks>
    /// A refusal is logged and not counted, and the next sweep looks again. The placement may have been taken away, or
    /// another check may have started first.
    /// </remarks>
    [Activity(Start)]
    public async Task<int> StartAsync(IReadOnlyList<Guid> instances)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var started = 0;

        foreach (var instanceId in instances)
        {
            var result = await orchestrator.StartDueDriftCheck.ExecuteAsync(
                new StartDueDriftCheckInput { InstanceId = instanceId }, ct);

            if (result.Refusals(data => data.StartDueDriftCheck) is { Count: > 0 } errors)
            {
                logger.LogWarning("Did not start a drift check at instance {InstanceId}: {Reason}", instanceId, errors[0].Message);
                continue;
            }

            if (result.Data!.StartDueDriftCheck.Id is not null)
                started++;
        }

        return started;
    }
}
