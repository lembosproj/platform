using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Says why a release entering a destination waits for its environment to be built. A provision there has not finished
/// building the foundation, or a slot that the destination covers (ADR015).
/// </summary>
/// <remarks>
/// A component or resource released into a slot whose environment is still being built would deploy onto a substrate
/// that does not exist yet — the cluster a chart needs, the account a module plans against. It would fail for a reason
/// that goes away by itself minutes later. So the destination waits for the provision, whatever its queue's
/// discipline, and the end of the provision lets it go on. A plan that changes nothing builds nothing, so nothing waits
/// for it.
/// </remarks>
public sealed class EnvironmentBuildCheck(IWorkflowReader workflows, IGroupExecutionReader executions)
{
    /// <param name="scope">The slots the destination covers; empty for every slot.</param>
    public async Task<string?> WhyAsync(
        DeliveryEnvironment environment,
        IReadOnlyCollection<string> scope,
        CancellationToken cancellationToken)
    {
        var provisions = (await workflows.ListRunningAsync(WorkflowType.Provision, environment.ToRef(), cancellationToken))
            .OfType<ProvisionWorkflow>()
            .OrderBy(workflow => workflow.CreatedAt);

        foreach (var workflow in provisions)
        {
            var ran = await executions.ListForAttemptAsync(workflow.Id, workflow.LatestAttempt!.Sequence, cancellationToken);

            var building = workflow.InstanceStepGroups.Any(group =>
                ran.FirstOrDefault(execution => execution.GroupKey == group.Key) is { IsEnded: false }
                && (group.Level == InstanceType.Foundation
                    || scope.Count == 0
                    || scope.Contains(group.SlotName, StringComparer.Ordinal)));

            if (!building)
                continue;

            return workflow.BuildsVersion is { } built && environment.FindVersion(built.Id) is { } version
                ? $"{environment.Name} is being built: the provision of version {version.VersionTag} has not finished. It "
                  + "starts once it has."
                : $"{environment.Name} is being built. It starts once that has finished.";
        }

        return null;
    }
}
