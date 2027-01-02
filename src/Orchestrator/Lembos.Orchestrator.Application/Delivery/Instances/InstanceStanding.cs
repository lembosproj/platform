using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>What stands at a workload instance, or what is being done to it, as one word a page shows.</summary>
public enum StandingStatus
{
    /// <summary>Its work is building it, and nothing stood there before.</summary>
    Creating = 1,

    /// <summary>Its work is changing what stands.</summary>
    Updating = 2,

    /// <summary>It is being torn down, or waits for its teardown to start.</summary>
    TearingDown = 3,

    /// <summary>A drift check is reading what stands, and changes nothing.</summary>
    Checking = 4,

    /// <summary>It was torn down, so nothing of it stands.</summary>
    TornDown = 5,

    /// <summary>It is placed, and nothing has been built yet.</summary>
    NotBuilt = 6,

    /// <summary>It stands, and nothing has reported on it yet.</summary>
    Unobserved = 7,

    /// <summary>A drift check found what stands changed outside Lembos.</summary>
    Drifted = 8,

    /// <summary>A deploy would change it: its versions or its values are not those it is asked for (ADR005).</summary>
    OutOfDate = 9,

    /// <summary>It stands as it is asked to.</summary>
    Current = 10,

    /// <summary>
    /// Its teardown ended before it finished, so part of it may still stand: its teardown is retried, or it is kept.
    /// </summary>
    TeardownStopped = 11,

    /// <summary>
    /// No build of it ever finished, but the last one stopped after it started to change what stands, so part of it
    /// may stand, and its state records what. Its run says what it made; it is built again, or torn down.
    /// </summary>
    PartlyBuilt = 12
}

/// <summary>What stands at an instance, and the work that holds it now.</summary>
/// <param name="Work">
/// The work that holds the instance, or the teardown it waits for: the run a page links to. Null where none does.
/// </param>
public sealed record InstanceStandingDto(StandingStatus Status, GroupExecutionSummaryDto? Work);

/// <summary>Works out an instance's standing, so that every page says it the same way.</summary>
/// <remarks>
/// Worked out here rather than on each page, because the AKS install test of 1.0.0 found two pages that said it
/// wrongly: a torn-down placement read as "no drift", and one being built read as torn down until its run ended.
/// </remarks>
public static class InstanceStandings
{
    /// <param name="latest">The newest work at the instance, whatever its outcome.</param>
    public static InstanceStandingDto Of(WorkloadInstanceModel instance, GroupExecutionSummaryDto? latest)
    {
        // Reached and not ended is what holds an instance (ADR012): work still queued behind another holds nothing yet.
        var holding = latest is { ReachedAt: not null, EndedAt: null } ? latest : null;
        var nothingStands = instance.Lifecycle is InstanceLifecycle.Pending or InstanceLifecycle.TornDown;

        if (holding is not null)
        {
            var doing = holding.WorkflowType switch
            {
                _ when instance.Lifecycle == InstanceLifecycle.TearingDown => StandingStatus.TearingDown,
                WorkflowType.Teardown => StandingStatus.TearingDown,
                WorkflowType.DriftCheck => StandingStatus.Checking,
                _ when nothingStands => StandingStatus.Creating,
                _ => StandingStatus.Updating
            };

            return new InstanceStandingDto(doing, holding);
        }

        return instance.Lifecycle switch
        {
            // A teardown that ended and left the instance going away failed or was stopped: one that finished ends it.
            InstanceLifecycle.TearingDown when latest is { WorkflowType: WorkflowType.Teardown, EndedAt: not null } =>
                new InstanceStandingDto(StandingStatus.TeardownStopped, latest),
            InstanceLifecycle.TearingDown => new InstanceStandingDto(
                StandingStatus.TearingDown, latest is { EndedAt: null } ? latest : null),
            InstanceLifecycle.TornDown => new InstanceStandingDto(StandingStatus.TornDown, null),
            InstanceLifecycle.Pending when StoppedPartway(latest) => new InstanceStandingDto(StandingStatus.PartlyBuilt, latest),
            InstanceLifecycle.Pending => new InstanceStandingDto(StandingStatus.NotBuilt, null),
            _ when instance.HasDrifted => new InstanceStandingDto(StandingStatus.Drifted, null),
            _ when instance.IsOutOfDate => new InstanceStandingDto(StandingStatus.OutOfDate, null),
            _ when instance.AwaitingFirstObservation => new InstanceStandingDto(StandingStatus.Unobserved, null),
            _ => new InstanceStandingDto(StandingStatus.Current, null)
        };
    }

    /// <summary>What stands at one of an environment's levels, its foundation or a slot, by the same rules.</summary>
    /// <param name="latest">The newest work at the level, whatever its outcome.</param>
    public static InstanceStandingDto Of(EnvironmentInstanceModel level, GroupExecutionSummaryDto? latest)
    {
        var holding = latest is { ReachedAt: not null, EndedAt: null } ? latest : null;

        if (holding is not null)
        {
            var doing = holding.WorkflowType switch
            {
                _ when level.Lifecycle == InstanceLifecycle.TearingDown => StandingStatus.TearingDown,
                WorkflowType.Teardown or WorkflowType.Drain => StandingStatus.TearingDown,
                _ when level.Lifecycle is InstanceLifecycle.Pending or InstanceLifecycle.TornDown => StandingStatus.Creating,
                _ => StandingStatus.Updating
            };

            return new InstanceStandingDto(doing, holding);
        }

        return level.Lifecycle switch
        {
            InstanceLifecycle.TearingDown when latest is { WorkflowType: WorkflowType.Teardown or WorkflowType.Drain, EndedAt: not null } =>
                new InstanceStandingDto(StandingStatus.TeardownStopped, latest),
            InstanceLifecycle.TearingDown => new InstanceStandingDto(
                StandingStatus.TearingDown, latest is { EndedAt: null } ? latest : null),
            InstanceLifecycle.TornDown => new InstanceStandingDto(StandingStatus.TornDown, null),
            InstanceLifecycle.Pending when StoppedPartway(latest) => new InstanceStandingDto(StandingStatus.PartlyBuilt, latest),
            InstanceLifecycle.Pending => new InstanceStandingDto(StandingStatus.NotBuilt, null),
            _ when level.IsOutOfDate => new InstanceStandingDto(StandingStatus.OutOfDate, null),
            _ => new InstanceStandingDto(StandingStatus.Current, null)
        };
    }

    /// <summary>
    /// Whether the last build ended short after it started to change what stands. A deployment is recorded only once an
    /// apply completes, so a level or placement it left part-made still reads as pending, though its state holds what
    /// the apply made (ADR005).
    /// </summary>
    private static bool StoppedPartway(GroupExecutionSummaryDto? latest) =>
        latest is
        {
            WorkflowType: WorkflowType.Provision or WorkflowType.Release,
            EndedAt: not null,
            ChangeStarted: true,
            Status: not StepStatus.Succeeded
        };
}
