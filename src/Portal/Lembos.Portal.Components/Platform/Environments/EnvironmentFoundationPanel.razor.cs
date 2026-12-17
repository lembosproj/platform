using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Environments;

public partial class EnvironmentFoundationPanel : ComponentBase
{
    /// <summary>The environment's foundation; null until the environment is first realised.</summary>
    [Parameter] public IFoundationInstanceFields? Foundation { get; set; }

    /// <summary>The environment, whose foundation's kept state the card reads.</summary>
    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    /// <summary>The environment's versions, which the deployment names by id and a reader knows by tag.</summary>
    [Parameter] public IReadOnlyList<IEnvironmentVersionDetail> Versions { get; set; } = [];

    /// <summary>Where a version's tag leads; null leaves the tag as text.</summary>
    [Parameter] public Func<string, string>? VersionHref { get; set; }

    /// <summary>The build that stopped partway, on the environment's Activity, where the foundation is partly built.</summary>
    private string? PartlyBuiltWorkHref =>
        Foundation is { Standing: { Status: StandingStatus.PartlyBuilt, Work: { } work } }
            ? EnvironmentLinks.Workflow(EnvironmentId, work.WorkflowId)
            : null;

    private string? TagOf(Guid? versionId) =>
        versionId is { } id ? Versions.FirstOrDefault(version => version.Id == id)?.VersionTag : null;

    /// <remarks>
    /// Being up to date only means something for a live foundation. So every other lifecycle says why there is no
    /// answer, rather than showing "matches". A pending foundation has nothing to match yet.
    /// </remarks>
    private static string StandingOf(IFoundationInstanceFields foundation) => foundation switch
    {
        { Standing.Status: StandingStatus.PartlyBuilt } =>
            "Partly built: its last build stopped after it began to apply, so part of it stands and its state records "
            + "what. Retry the build, or tear the environment down.",
        { IsOutOfDate: true } => "Out of date: the foundation is not what the version in force asks for.",
        { Lifecycle: InstanceLifecycle.Live } => "Up to date: matches what was asked for.",
        { Lifecycle: InstanceLifecycle.Pending } => "Nothing stands yet to compare.",
        { Lifecycle: InstanceLifecycle.TearingDown } => "Being torn down, so it is not compared.",
        _ => "Torn down: nothing stands to compare."
    };

    /// <remarks>
    /// Told apart because they send a reader different ways. A torn-down foundation existed once. Any other foundation
    /// is still to come.
    /// </remarks>
    private static string NothingDeployedOf(IFoundationInstanceFields foundation) => foundation switch
    {
        { Standing.Status: StandingStatus.PartlyBuilt } => "No build finished.",
        { Lifecycle: InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown } => "Nothing stands.",
        _ => "Nothing stands yet."
    };
}
