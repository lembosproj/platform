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
    public static string Label(StandingState state) => state switch
    {
        StandingState.Creating => "creating",
        StandingState.Updating => "updating",
        StandingState.TearingDown => "tearing down",
        StandingState.Checking => "checking",
        StandingState.TornDown => "torn down",
        StandingState.NotBuilt => "not built yet",
        StandingState.Unobserved => "unobserved",
        StandingState.Drifted => "drifted",
        StandingState.OutOfDate => "out of date",
        _ => "no drift"
    };

    /// <remarks>
    /// Drift is a warning, never an error, because nothing failed (ADR017). Work under way, out of date and not built
    /// yet are information. What stands as asked is the ordinary case; what no longer stands spends no colour.
    /// </remarks>
    public static Color Color(StandingState state) => state switch
    {
        StandingState.Drifted or StandingState.TearingDown => MudBlazor.Color.Warning,
        StandingState.Creating or StandingState.Updating or StandingState.Checking or StandingState.NotBuilt
            or StandingState.Unobserved or StandingState.OutOfDate => MudBlazor.Color.Info,
        StandingState.Current => MudBlazor.Color.Success,
        _ => MudBlazor.Color.Default
    };

    public static string Explanation(StandingState state) => state switch
    {
        StandingState.Creating => "Its run is building it. Nothing stood here before.",
        StandingState.Updating => "Its run is changing what stands.",
        StandingState.TearingDown => "Being torn down, or waiting for its teardown to start.",
        StandingState.Checking => "A drift check is reading what stands. It changes nothing.",
        StandingState.TornDown => "Torn down: nothing of it stands, so nothing is compared.",
        StandingState.NotBuilt => "Placed, and nothing has been built here yet.",
        StandingState.Unobserved => "Nothing has reported yet, so there is nothing to compare against.",
        StandingState.Drifted => "A drift check found what stands changed outside Lembos.",
        StandingState.OutOfDate => "What runs is not what it is asked to run: a release is under way or did not finish.",
        _ => "It stands as it is asked to."
    };

    /// <summary>Whether its work is under way, so a page links the word to the run.</summary>
    public static bool IsUnderWay(StandingState state) =>
        state is StandingState.Creating or StandingState.Updating or StandingState.TearingDown or StandingState.Checking;

    /// <summary>The run on its subject's Activity tab, open on the group that holds the placement.</summary>
    public static string WorkHref(IGroupExecutionSummaryFields work) =>
        WorkflowLinks.Group(
            (InstanceTypes.SubjectType(work.SubjectType) ?? EntityTypes.Components).HrefFor(work.SubjectId),
            work.WorkflowId, work.Attempt, work.GroupKey);
}
