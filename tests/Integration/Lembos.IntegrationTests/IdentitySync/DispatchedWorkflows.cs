using Temporalio.Client;

namespace Lembos.IntegrationTests.IdentitySync;

/// <summary>
/// The workflows the Orchestrator's dispatcher started for one person, found through Temporal's visibility.
/// </summary>
/// <remarks>
/// Visibility rather than the trigger table, because the dispatcher deletes the row the moment the workflow is
/// started and a read can lose that race — on a fast pass, every read does. Its id is derived from the row, so
/// the durable way back to it is the workflow type, the time, and the person named in its input. A harness's
/// own runs share the type; the dispatcher's carry the trigger map's prefix.
/// </remarks>
internal static class DispatchedWorkflows
{
    /// <summary>
    /// The first <paramref name="workflowType"/> the dispatcher started for <paramref name="userId"/> since
    /// <paramref name="since"/>, failing the test if none appears within 30 seconds.
    /// </summary>
    /// <remarks>
    /// <paramref name="idPrefix"/> is the trigger map's prefix for the workflow, which is what sets the
    /// dispatcher's starts apart. <paramref name="since"/> is allowed a minute's slack for clock skew between
    /// this process and Temporal.
    /// </remarks>
    public static async Task<WorkflowExecution> WaitForAsync(
        ITemporalClient client,
        string workflowType,
        string idPrefix,
        Guid userId,
        DateTime since,
        CancellationToken cancellationToken)
    {
        var query =
            $"WorkflowType = '{workflowType}' "
            + $"AND StartTime >= '{since.AddMinutes(-1):yyyy-MM-dd'T'HH:mm:ss'Z'}'";
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            await foreach (var execution in client.ListWorkflowsAsync(query))
            {
                if (!execution.Id.StartsWith(idPrefix, StringComparison.Ordinal))
                    continue;

                var handle = client.GetWorkflowHandle(execution.Id, execution.RunId);
                var history = await handle.FetchHistoryAsync();
                var input = history.Events.First().WorkflowExecutionStartedEventAttributes.Input.Payloads_[0].Data.ToStringUtf8();

                if (input.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase))
                    return execution;
            }

            await Task.Delay(500, cancellationToken);
        }

        Assert.Fail($"No {workflowType} for {userId} was started by the dispatcher.");
        return null!;
    }
}
