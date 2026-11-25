using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>What stands at a workload instance, or what is being done to it, as one word a page shows.</summary>
public enum StandingState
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
    /// Its teardown ended before it finished, so part of it may still stand: it is torn down again, or kept.
    /// </summary>
    TeardownStopped = 11
}

/// <summary>What stands at an instance, and the work that holds it now.</summary>
/// <param name="Work">
/// The work that holds the instance, or the teardown it waits for: the run a page links to. Null where none does.
/// </param>
public sealed record InstanceStandingDto(StandingState State, GroupExecutionSummaryDto? Work);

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
        var nothingStands = instance.Lifecycle is InstanceLifecycle.Pending or InstanceLifecycle.Terminated;

        if (holding is not null)
        {
            var doing = holding.WorkflowType switch
            {
                _ when instance.Lifecycle == InstanceLifecycle.Terminating => StandingState.TearingDown,
                WorkflowType.Teardown => StandingState.TearingDown,
                WorkflowType.DriftCheck => StandingState.Checking,
                _ when nothingStands => StandingState.Creating,
                _ => StandingState.Updating
            };

            return new InstanceStandingDto(doing, holding);
        }

        return instance.Lifecycle switch
        {
            // A teardown that ended and left the instance going away failed or was stopped: one that finished ends it.
            InstanceLifecycle.Terminating when latest is { WorkflowType: WorkflowType.Teardown, EndedAt: not null } =>
                new InstanceStandingDto(StandingState.TeardownStopped, latest),
            InstanceLifecycle.Terminating => new InstanceStandingDto(
                StandingState.TearingDown, latest is { EndedAt: null } ? latest : null),
            InstanceLifecycle.Terminated => new InstanceStandingDto(StandingState.TornDown, null),
            InstanceLifecycle.Pending => new InstanceStandingDto(StandingState.NotBuilt, null),
            _ when instance.HasDrifted => new InstanceStandingDto(StandingState.Drifted, null),
            _ when instance.IsOutOfDate => new InstanceStandingDto(StandingState.OutOfDate, null),
            _ when instance.AwaitingFirstObservation => new InstanceStandingDto(StandingState.Unobserved, null),
            _ => new InstanceStandingDto(StandingState.Current, null)
        };
    }
}
