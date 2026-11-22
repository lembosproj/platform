using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>One predefined action of a workflow, fixed when the workflow is created (ADR012).</summary>
/// <param name="Key">Unique within its group: what an execution of it is found by.</param>
/// <param name="Type">What it does, and so what its report holds.</param>
/// <param name="DependsOn">
/// Keys of the steps of its group that must pass before it does its work; it waits for nothing it does not name.
/// </param>
public sealed record Step(string Key, WorkflowStepType Type, string Label, IReadOnlyList<string>? DependsOn = null)
{
    public string Key { get; } = string.IsNullOrWhiteSpace(Key)
        ? throw new OrchestratorDomainException("A step needs a key.")
        : Key;

    public string Label { get; } = string.IsNullOrWhiteSpace(Label)
        ? throw new OrchestratorDomainException($"Step '{Key}' needs a label.")
        : Label;

    public IReadOnlyList<string> DependsOn { get; } = DependsOn ?? [];

    // By its dependencies' keys rather than the list's identity: a step read back is the step that was laid out.
    public bool Equals(Step? other) =>
        other is not null && Key == other.Key && Type == other.Type && Label == other.Label
        && DependsOn.SequenceEqual(other.DependsOn);

    public override int GetHashCode() => HashCode.Combine(Key, Type, Label);
}

/// <summary>
/// Steps that move together, fixed when the workflow is created (ADR012): one thing checked, one reading, a gate, or
/// one instance applied or planned. Each type has a class with its own fields and rules.
/// </summary>
/// <remarks>A definition only. What a group did in an attempt is a <see cref="GroupExecution"/>.</remarks>
public abstract class StepGroup : Entity
{
    private readonly List<Step> _steps = [];
    private readonly List<string> _dependsOn = [];

    public Guid WorkflowId { get; private set; }

    public StepGroupType Type { get; private set; }

    /// <summary>Unique within its workflow, and meaningful to the type that laid it out.</summary>
    public string Key { get; private set; } = null!;

    public string Label { get; private set; } = null!;

    /// <summary>Where it is drawn among its siblings.</summary>
    public int Order { get; private set; }

    public IReadOnlyList<string> DependsOn => _dependsOn.AsReadOnly();

    public IReadOnlyList<Step> Steps => _steps.AsReadOnly();

    // EF Core
    protected StepGroup() { }

    /// <param name="dependsOn">
    /// Keys of the groups that must pass before it is reached; none for a group reached as soon as its attempt opens.
    /// </param>
    protected StepGroup(
        StepGroupType type, string key, string label, IReadOnlyList<Step> steps, IReadOnlyList<string>? dependsOn)
    {
        ArgumentNullException.ThrowIfNull(steps);

        if (string.IsNullOrWhiteSpace(key))
            throw new OrchestratorDomainException("A step group needs a key.");
        if (steps.Count == 0)
            throw new OrchestratorDomainException($"Step group '{key}' has no steps.");

        var repeated = steps.GroupBy(step => step.Key, StringComparer.Ordinal).FirstOrDefault(keys => keys.Count() > 1);
        if (repeated is not null)
            throw new OrchestratorDomainException($"Step group '{key}' names step '{repeated.Key}' twice.");

        // Listed in an order its dependencies allow, so the steps are a graph without cycles and read top to bottom.
        foreach (var (step, index) in steps.Select((step, index) => (step, index)))
        {
            var unknown = step.DependsOn.FirstOrDefault(before => steps.Take(index).All(earlier => earlier.Key != before));
            if (unknown is not null)
            {
                throw new OrchestratorDomainException(
                    $"Step '{step.Key}' of group '{key}' follows '{unknown}', which is not listed before it.");
            }
        }

        Id = Guid.CreateVersion7();
        Type = type;
        Key = key;
        Label = label;
        _steps.AddRange(steps);
        _dependsOn.AddRange(dependsOn ?? []);
    }

    /// <summary>Makes it also wait for the group <paramref name="groupKey"/>, such as a gate it is behind.</summary>
    internal void Follow(string groupKey)
    {
        if (!_dependsOn.Contains(groupKey, StringComparer.Ordinal))
            _dependsOn.Insert(0, groupKey);
    }

    /// <summary>Joins the workflow that lays it out, at its place among its siblings.</summary>
    internal void Attach(Guid workflowId, int order)
    {
        if (WorkflowId != Guid.Empty && WorkflowId != workflowId)
            throw new OrchestratorDomainException($"Step group '{Key}' already belongs to another workflow.");

        WorkflowId = workflowId;
        Order = order;
    }

    public Step? FindStep(string key) => _steps.FirstOrDefault(step => step.Key == key);

    /// <summary>
    /// The instance it holds while it runs (ADR012): one group at a time acts on an instance. Null for a group that
    /// holds none, such as a gate or a check.
    /// </summary>
    public virtual EntityRef? Holds => null;
}

/// <summary>
/// The wait before any instance is touched: a published environment version's build waiting for its turn behind the
/// work on its environment made before it.
/// </summary>
public sealed class GateStepGroup : StepGroup
{
    // EF Core
    private GateStepGroup() { }

    public GateStepGroup(string key, string label, IReadOnlyList<Step> steps, IReadOnlyList<string>? dependsOn = null)
        : base(StepGroupType.Gate, key, label, steps, dependsOn)
    {
    }
}

/// <summary>One thing a connection check asks: a target, a credential's use, a blueprint version's artifacts.</summary>
public sealed class CheckStepGroup : StepGroup
{
    // EF Core
    private CheckStepGroup() { }

    public CheckStepGroup(string key, string label, IReadOnlyList<Step> steps, IReadOnlyList<string>? dependsOn = null)
        : base(StepGroupType.Check, key, label, steps, dependsOn)
    {
    }
}

/// <summary>A reading of one level's source: fetch, read, record, and the import asked for.</summary>
public sealed class InspectStepGroup : StepGroup
{
    // EF Core
    private InspectStepGroup() { }

    public InspectStepGroup(string key, string label, IReadOnlyList<Step> steps, IReadOnlyList<string>? dependsOn = null)
        : base(StepGroupType.Inspect, key, label, steps, dependsOn)
    {
    }
}
