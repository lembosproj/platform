using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// A gate of one environment a release goes into (ADR015): its entry gate, which has to pass before anything is
/// deployed or taken away there, or its exit gate, which passes once all of that has. The Orchestrator passes its
/// steps; it runs no tool and holds no instance.
/// </summary>
public sealed class DestinationStepGroup : StepGroup
{
    /// <summary>The node of the path whose environment it gates; null for an environment the version leaves.</summary>
    public string? NodeKey { get; private set; }

    public EntityRef EnvironmentRef { get; private set; } = null!;

    /// <summary>Whether its environment is production: the release reaches production once it deploys here.</summary>
    public bool IsProduction { get; private set; }

    /// <summary>
    /// Whether the version leaves its environment: the environment is not on the path, so the release only takes away
    /// what is deployed there.
    /// </summary>
    public bool Leaves { get; private set; }

    /// <summary>Whether it is the environment's exit gate, after every group there, not its entry gate.</summary>
    public bool Exits { get; private set; }

    /// <summary>
    /// What its keys and its groups' keys are made from: the node's key, or the environment's id where it has none.
    /// </summary>
    public string Stop => StopOf(NodeKey, EnvironmentRef.Id);

    // EF Core
    private DestinationStepGroup() { }

    private DestinationStepGroup(
        string key,
        string label,
        IReadOnlyList<Step> steps,
        IReadOnlyList<string> dependsOn,
        string? nodeKey,
        EntityRef environmentRef,
        bool isProduction,
        bool leaves,
        bool exits)
        : base(StepGroupType.Destination, key, label, steps, dependsOn)
    {
        if (environmentRef?.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("A destination must be in an environment.");

        NodeKey = nodeKey;
        EnvironmentRef = environmentRef;
        IsProduction = isProduction;
        Leaves = leaves;
        Exits = exits;
    }

    public static string StopOf(string? nodeKey, Guid environmentId) => nodeKey ?? $"{environmentId:N}";

    public static string EnteringKeyOf(string nodeKey) => $"enter-{nodeKey}";

    public static string ExitKeyOf(DestinationStepGroup entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return $"exit-{entry.Stop}";
    }

    /// <summary>Enters the environment at node <paramref name="nodeKey"/> of a release's path.</summary>
    /// <param name="environmentName">What the environment is called, for the group's label.</param>
    /// <param name="after">The exit gates of the environments it is entered from, which must pass first.</param>
    public static DestinationStepGroup Entering(
        string nodeKey,
        EntityRef environmentRef,
        string environmentName,
        bool isProduction,
        IReadOnlyList<string> after)
    {
        if (string.IsNullOrWhiteSpace(nodeKey))
            throw new OrchestratorDomainException("A destination needs the key of its node.");

        List<Step> steps =
        [
            new(Keys.Policy, WorkflowStepType.EvaluatePolicy, "Policy"),
            new(Keys.Destination, WorkflowStepType.AwaitDestination, "Queue", [Keys.Policy])
        ];

        return new DestinationStepGroup(
            EnteringKeyOf(nodeKey), $"Enter {environmentName}", steps, after, nodeKey, environmentRef, isProduction,
            leaves: false, exits: false);
    }

    public static DestinationStepGroup Leaving(EntityRef environmentRef, string environmentName)
    {
        ArgumentNullException.ThrowIfNull(environmentRef);

        return new DestinationStepGroup(
            $"enter-{StopOf(null, environmentRef.Id)}",
            $"Enter {environmentName}",
            [new Step(Keys.Destination, WorkflowStepType.AwaitDestination, "Queue")],
            [],
            nodeKey: null,
            environmentRef,
            isProduction: false,
            leaves: true,
            exits: false);
    }

    /// <summary>Exits the environment <paramref name="entry"/> enters, once every group in it has passed.</summary>
    /// <param name="environmentName">What the environment is called, for the group's label.</param>
    /// <param name="after">
    /// The groups of the environment that no other group there follows. Where there are none, the exit gate follows the
    /// entry gate alone.
    /// </param>
    public static DestinationStepGroup Exiting(DestinationStepGroup entry, string environmentName, IReadOnlyList<string> after)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(after);

        if (entry.Exits)
            throw new OrchestratorDomainException("An exit gate follows an entry gate.");

        return new DestinationStepGroup(
            ExitKeyOf(entry),
            $"Exit {environmentName}",
            [new Step(Keys.Exit, WorkflowStepType.ExitDestination, "Exit")],
            after.Count == 0 ? [entry.Key] : after,
            entry.NodeKey,
            entry.EnvironmentRef,
            entry.IsProduction,
            entry.Leaves,
            exits: true);
    }
}
