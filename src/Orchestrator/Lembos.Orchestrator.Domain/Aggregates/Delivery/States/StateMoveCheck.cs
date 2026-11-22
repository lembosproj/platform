using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

/// <summary>
/// Refuses work that would keep an instance's module state somewhere other than where its deployment keeps it. The
/// work would find no state there and build everything again beside what is deployed (ADR011).
/// </summary>
/// <remarks>
/// A plan or an apply does not move state, so refusing is the only answer that keeps the deployment described. A
/// teardown is not checked: it goes where the deployment it undoes went.
/// </remarks>
public static class StateMoveCheck
{
    /// <param name="standing">The instance's deployment of the subject at this level. Null where there is none.</param>
    /// <param name="state">Where this work would keep the state.</param>
    /// <param name="stateTarget">The target under the state's key, for a state that a target keeps.</param>
    public static void EnsureStays(
        Deployment? standing, BlueprintToolType tool, TerraformState? state, EntityRef? stateTarget, string subject)
    {
        if (!tool.IsModuleTool()
            || state is null
            || standing?.ToolContext is not ModuleContext { State: var kept } context)
        {
            return;
        }

        if (state.Moves(kept))
        {
            throw new OrchestratorDomainException(
                $"What stands of {subject} keeps its {context.Type} {kept}, and this work would keep it as {state}, where it "
                + "would find none and build everything again. A plan or an apply does not move state: keep the level's "
                + "state where it was — or take down what stands first.");
        }

        if (kept.Key is not null && standing.ExecutionTargetRef is { } keptIn && stateTarget is not null
            && keptIn != stateTarget)
        {
            throw new OrchestratorDomainException(
                $"What stands of {subject} keeps its {context.Type} state in target {keptIn.Id}, and this work would keep it "
                + $"in {stateTarget.Id}, where it would find none and build everything again. A plan or an apply does not "
                + "move state: keep the level's state key, and the target under it, where they were — or take down what "
                + "stands first.");
        }
    }
}
