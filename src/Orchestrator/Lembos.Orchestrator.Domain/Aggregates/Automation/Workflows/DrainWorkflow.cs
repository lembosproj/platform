using Lembos.Core.Automation;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Empties one slot (ADR012). A <see cref="DrainStepGroup"/> waits for the placements in the slot to leave. Unless the
/// slot is kept, the slot level's <see cref="TeardownStepGroup"/> follows it, and its policy step asks decommission
/// policy of its destroy.
/// </summary>
/// <remarks>
/// Its subject is the environment. When the slot is kept, the drain ends once the slot is empty, and the slot stays
/// drained: nothing new is placed or rolled out there until it is made schedulable again or torn down.
/// </remarks>
public sealed class DrainWorkflow : InstanceWorkflow
{
    // EF Core
    private DrainWorkflow() { }

    private DrainWorkflow(EntityRef environment, IReadOnlyList<StepGroup> groups, Guid? createdById)
        : base(WorkflowType.Drain, environment, groups, createdById)
    {
    }

    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.DecommissionTime;

    public DrainStepGroup Drain => DrainStepGroups.Single();

    /// <summary>Whether the slot is kept once it is empty: nothing is destroyed and the slot is not ended.</summary>
    public bool KeepsSlot => InstanceStepGroups.Count == 0 && !Drain.EndsSlot;

    /// <param name="slotLevel">
    /// The teardown of the slot's own level, after the drain; null where the slot is kept, or has no level of its own.
    /// </param>
    public static DrainWorkflow For(
        EntityRef environment, DrainStepGroup drain, TeardownStepGroup? slotLevel, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(drain);

        if (slotLevel is not null && (!slotLevel.DependsOn.Contains(drain.Key) || slotLevel.InstanceRef != drain.SlotRef))
            throw new OrchestratorDomainException("A slot's teardown destroys its own slot, after its drain.");

        if (slotLevel is not null && drain.EndsSlot)
            throw new OrchestratorDomainException("A slot with a level of its own is ended by that level's teardown, not by its drain.");

        return new DrainWorkflow(environment, slotLevel is null ? [drain] : [drain, slotLevel], createdById);
    }
}
