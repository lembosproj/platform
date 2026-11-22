using Lembos.Core.Automation;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Destroys what is deployed at instances and ends them (ADR012): a <see cref="TeardownStepGroup"/> per instance.
/// Decommission policy is asked once for all of them when a person asks for the teardown.
/// </summary>
/// <remarks>
/// Its subject is what it tears down: the component or the resource whose placement goes, or the environment. A person
/// asks for it and says why. A release's departures are teardown groups of that release, not teardown workflows.
/// </remarks>
public sealed class TeardownWorkflow : InstanceWorkflow
{
    public const int MaxReasonLength = 500;

    // EF Core
    private TeardownWorkflow() { }

    private TeardownWorkflow(EntityRef subject, IReadOnlyList<StepGroup> groups, string reason, Guid? createdById)
        : base(WorkflowType.Teardown, subject, groups, createdById)
    {
        Reason = reason;
    }

    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.DecommissionTime;

    /// <summary>Why it was asked for, as the person who asked wrote it.</summary>
    public string Reason { get; private set; } = null!;

    /// <param name="groups">Its teardown step groups, and for an environment, the drain of each slot.</param>
    public static TeardownWorkflow For(
        EntityRef subject, IReadOnlyList<StepGroup> groups, string reason, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var said = string.IsNullOrWhiteSpace(reason)
            ? throw new OrchestratorDomainException("A teardown says why it is asked for.")
            : reason.Trim();

        if (said.Length > MaxReasonLength)
            throw new OrchestratorDomainException($"A reason is at most {MaxReasonLength} characters; this one has {said.Length}.");

        if (groups.FirstOrDefault(group => group is not (TeardownStepGroup or DrainStepGroup)) is { } other)
            throw new OrchestratorDomainException($"A teardown has no {other.Type} step group.");

        return new TeardownWorkflow(subject, groups, said, createdById);
    }
}
