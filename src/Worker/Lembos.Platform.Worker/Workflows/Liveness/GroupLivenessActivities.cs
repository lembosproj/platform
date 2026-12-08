using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.Liveness.Configuration;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Liveness;

/// <param name="ConcurrencyToken">Its token when listed. The Orchestrator does not settle a group that changed.</param>
internal sealed record QuietGroup(
    Guid Id, Guid WorkflowId, int Attempt, string GroupKey, StepGroupType GroupType, long ConcurrencyToken);

/// <summary>
/// Asks the Orchestrator which group executions have gone quiet, asks Temporal what runs each, and has the Orchestrator
/// settle the ones nothing does (ADR012).
/// </summary>
internal sealed class GroupLivenessActivities(
    IOrchestratorInternalClient orchestrator,
    LivenessConfig config,
    ILogger<GroupLivenessActivities> logger)
{
    internal const string ListQuiet = "group-liveness-list-quiet";
    internal const string Settle = "group-liveness-settle";

    [Activity(ListQuiet)]
    public async Task<IReadOnlyList<QuietGroup>> ListQuietAsync(int take)
    {
        var result = await orchestrator.GetQuietGroupExecutions.ExecuteAsync(
            DateTimeOffset.UtcNow - config.QuietFor, take, ActivityExecutionContext.Current.CancellationToken);
        result.EnsureNoErrors();

        return
        [
            .. result.Data!.QuietGroupExecutions.Select(group => new QuietGroup(
                group.Id, group.WorkflowId, group.Attempt, group.GroupKey, group.GroupType, group.ConcurrencyToken))
        ];
    }

    /// <summary>Settles the groups that nothing is running, and returns how many.</summary>
    /// <remarks>
    /// The Orchestrator refuses a group that changed since it was listed. That refusal is logged and not counted, and
    /// the next sweep looks again.
    /// </remarks>
    [Activity(Settle)]
    public async Task<int> SettleAsync(IReadOnlyList<QuietGroup> groups)
    {
        var context = ActivityExecutionContext.Current;
        var client = context.TemporalClient;
        var ct = context.CancellationToken;
        var settled = 0;

        foreach (var group in groups)
        {
            List<WorkflowState> found = [];

            foreach (var workflowId in WorkflowsOf(group))
                found.Add(await DescribeAsync(client, workflowId, ct));

            if (GroupLivenessCheck.Decide(found) == LivenessVerdict.Settle && await SettleAsync(group, ct))
                settled++;
        }

        return settled;
    }

    /// <summary>The Temporal workflows that may be running <paramref name="group"/>'s steps.</summary>
    private static IReadOnlyList<string> WorkflowsOf(QuietGroup group) => group.GroupType switch
    {
        StepGroupType.Check => [PlatformWorkflows.CheckConnectionWorkflowId(group.WorkflowId, group.Attempt)],
        StepGroupType.Inspect => [PlatformWorkflows.InspectWorkflowId(group.WorkflowId, group.Attempt)],
        _ =>
        [
            PlatformWorkflows.InstanceStepGroupPlanWorkflowId(group.WorkflowId, group.Attempt, group.GroupKey),
            PlatformWorkflows.InstanceStepGroupApplyWorkflowId(group.WorkflowId, group.Attempt, group.GroupKey),
            PlatformWorkflows.InstanceStepGroupCancelWorkflowId(group.WorkflowId, group.Attempt, group.GroupKey)
        ]
    };

    private async Task<bool> SettleAsync(QuietGroup group, CancellationToken ct)
    {
        var result = await orchestrator.SettleQuietGroupExecution.ExecuteAsync(
            new SettleQuietGroupExecutionInput { Id = group.Id, ExpectedConcurrencyToken = group.ConcurrencyToken },
            ct);

        if (result.Refusals(data => data.SettleQuietGroupExecution) is { Count: > 0 } errors)
        {
            logger.LogWarning(
                "Did not settle group execution {GroupExecutionId}: {Reason}", group.Id, errors[0].Message);
            return false;
        }

        logger.LogWarning(
            "Group {GroupKey} of workflow {WorkflowId} had a step running and nothing was running it; it is settled.",
            group.GroupKey, group.WorkflowId);
        return true;
    }

    private static async Task<WorkflowState> DescribeAsync(
        ITemporalClient client, string workflowId, CancellationToken ct)
    {
        try
        {
            var description = await client.GetWorkflowHandle(workflowId).DescribeAsync(
                new WorkflowDescribeOptions { Rpc = new RpcOptions { CancellationToken = ct } });

            return description.Status == WorkflowExecutionStatus.Running ? WorkflowState.Running : WorkflowState.Closed;
        }
        catch (RpcException missing) when (missing.Code == RpcException.StatusCode.NotFound)
        {
            return WorkflowState.NotFound;
        }
    }
}
