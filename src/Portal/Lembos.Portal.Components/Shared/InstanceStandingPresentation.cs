using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>How a placement's standing reads, the same on every page that lists one.</summary>
/// <remarks>
/// The server decides the standing (<c>standing.state</c>), so a page never works out from the lifecycle and the drift
/// flags whether something stands. Two pages that did found it wrong: a torn-down placement read as "no drift" in
/// green, and one being built read as torn down until its run ended.
/// </remarks>
public static class InstanceStandingPresentation
{
    public static string Label(StandingStatus state) => state switch
    {
        StandingStatus.Creating => "creating",
        StandingStatus.Updating => "updating",
        StandingStatus.TearingDown => "tearing down",
        StandingStatus.Checking => "checking",
        StandingStatus.TornDown => "torn down",
        StandingStatus.NotBuilt => "not built yet",
        StandingStatus.Unobserved => "unobserved",
        StandingStatus.Drifted => "drifted",
        StandingStatus.OutOfDate => "out of date",
        StandingStatus.TeardownStopped => "teardown stopped",
        StandingStatus.PartlyBuilt => "partly built",
        _ => "no drift"
    };

    /// <remarks>
    /// Drift is a warning, never an error, because nothing failed (ADR017). Work under way, out of date and not built
    /// yet are information. What stands as asked is the ordinary case; what no longer stands spends no colour.
    /// </remarks>
    public static Color Color(StandingStatus state) => state switch
    {
        StandingStatus.Drifted or StandingStatus.TearingDown or StandingStatus.TeardownStopped
            or StandingStatus.PartlyBuilt => MudBlazor.Color.Warning,
        StandingStatus.Creating or StandingStatus.Updating or StandingStatus.Checking or StandingStatus.NotBuilt
            or StandingStatus.Unobserved or StandingStatus.OutOfDate => MudBlazor.Color.Info,
        StandingStatus.Current => MudBlazor.Color.Success,
        _ => MudBlazor.Color.Default
    };

    public static string Explanation(StandingStatus state) => state switch
    {
        StandingStatus.Creating => "Its run is building it. Nothing stood here before.",
        StandingStatus.Updating => "Its run is changing what stands.",
        StandingStatus.TearingDown => "Being torn down, or waiting for its teardown to start.",
        StandingStatus.Checking => "A drift check is reading what stands. It changes nothing.",
        StandingStatus.TornDown => "Torn down: nothing of it stands, so nothing is compared.",
        StandingStatus.NotBuilt => "Placed, and nothing has been built here yet.",
        StandingStatus.Unobserved => "Nothing has reported yet, so there is nothing to compare against.",
        StandingStatus.Drifted => "A drift check found what stands changed outside Lembos.",
        StandingStatus.OutOfDate => "What runs is not what it is asked to run: a release is under way or did not finish.",
        StandingStatus.TeardownStopped => "Its teardown ended before it finished, so part of it may still stand. Retry the teardown, or keep it.",
        StandingStatus.PartlyBuilt => "No build of it finished, but the last one stopped after it began to change what stands, so part of it may stand, and its state records what. Retry the build, or tear it down.",
        _ => "It stands as it is asked to."
    };

    /// <summary>
    /// Whether the standing already says what the lifecycle says, so a title that shows both would repeat itself, or read
    /// "tearing down" beside a teardown that stopped. The standing is the one to keep: it explains itself, and links to
    /// the work.
    /// </summary>
    public static bool Says(StandingStatus? state, InstanceLifecycle lifecycle) => (state, lifecycle) is
        (StandingStatus.TornDown, InstanceLifecycle.TornDown)
        or (StandingStatus.TearingDown or StandingStatus.TeardownStopped, InstanceLifecycle.TearingDown);

    /// <summary>The run on its subject's Activity tab, open on the group that holds the placement.</summary>
    public static string WorkHref(IGroupExecutionSummaryFields work) =>
        WorkflowLinks.Group(
            (InstanceTypes.SubjectType(work.SubjectType) ?? EntityTypes.Components).HrefFor(work.SubjectId),
            work.WorkflowId, work.Attempt, work.GroupKey);
}
