using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting.Workers;
using Lembos.Platform.Worker.Tools.Execution;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>Fetches a draft level's source, reads what it declares, and records it.</summary>
/// <remarks>
/// Served on each tool fleet's check queue (<see cref="CheckWorker"/>), so a reading never waits for a tool step. It
/// runs as the Execution Agent, which may obtain the source's credential, move the inspect's steps and record the
/// reading, but may change nothing in the draft. A retry fetches and sends the whole reading again, because a part sent
/// again changes nothing.
/// </remarks>
internal sealed class InspectActivities(IOrchestratorInternalClient orchestrator, SourceInterfaceReader reader)
{
    [Activity(InspectActivityNames.Read)]
    public async Task ReadAsync(InspectContext context)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        var found = await orchestrator.FindStepsAsync(context.Steps, ct);
        List<WorkflowStep> open = [.. context.Steps.Where(step => found[step] is { } state && !state.IsEnded())];

        if (open.Count == 0 || context.Step(InspectKeys.Fetch) is not { } fetch)
            return;

        var slot = BlueprintTools.IsSlot(context.Level);
        var version = (await orchestrator.ReadVersionAsync(context.BlueprintVersionId, ct))?.Version;

        // Discarded, published or left without a source since the inspect was routed: there is nothing to read.
        if (InspectReasons.Unread(version, slot) is { } why)
        {
            foreach (var step in open)
                await orchestrator.PassStepAsync(step, why, ct);

            return;
        }

        if (found[fetch] is { } state && !state.IsEnded())
            await orchestrator.StartStepAsync(fetch, ct);

        await reader.ReadAsync(
            fetch.GroupExecutionId, BlueprintTools.SourceAt(version!, slot)!, BlueprintTools.TypeAt(version!, slot), ct);
    }
}
