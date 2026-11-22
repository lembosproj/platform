using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>The step keys the Orchestrator lays an instance step group out with.</summary>
/// <remarks>
/// A copy of the Orchestrator's <c>InstanceWorkflow.Keys</c>, because the worker references nothing of its domain. A
/// key that no longer matches causes no error: its step is left for the last sweep, which ends it as not reached. The
/// group's own key is never assumed, because it names the instance, such as <c>foundation</c> or
/// <c>slot-eu-west-1a</c>.
/// </remarks>
internal static class StepKeys
{
    /// <summary>
    /// The Orchestrator's step: the grace a teardown waits out before it plans. The Orchestrator passes it before the
    /// plan half starts, and the worker never moves it.
    /// </summary>
    public const string Grace = "grace";

    /// <summary>The Orchestrator's step: it resolves what the tool works from when the group starts.</summary>
    public const string Resolve = "resolve";

    /// <summary>
    /// The workspace prepared — sessions, state, the module or the chart, its values — and the tool initialised in it.
    /// </summary>
    public const string Init = "init";

    /// <summary>A module's plan, or a teardown's plan to destroy.</summary>
    public const string Plan = "plan";

    public const string Render = "render";

    /// <summary>
    /// A chart's plan: the rendered manifest compared with what the release holds. A teardown compares what the release
    /// holds with nothing.
    /// </summary>
    public const string Diff = "diff";

    /// <summary>
    /// A drift check's question: what changed outside the tool since it last applied. A module answers with a
    /// refresh-only plan.
    /// </summary>
    public const string Drift = "drift";

    /// <summary>
    /// The Orchestrator's step: it judges the plan by policy, and waits for the people the policies ask to agree. The
    /// worker asks for it, and never moves it otherwise.
    /// </summary>
    public const string Policy = "policy";

    public const string Apply = "apply";

    public const string Outputs = "outputs";

    /// <summary>A chart installed or upgraded.</summary>
    public const string Upgrade = "upgrade";

    /// <summary>What a release runs, read once it was installed.</summary>
    public const string Status = "status";

    /// <summary>A teardown's approved plan to destroy applied: what a module built is destroyed.</summary>
    public const string Destroy = "destroy";

    public const string Uninstall = "uninstall";

    /// <summary>
    /// The Orchestrator's step: it ends a teardown's instance once what was there is gone. The apply half asks for it
    /// after the destroy or the uninstall.
    /// </summary>
    public const string Decommission = "decommission";

    /// <summary>
    /// The tool's steps in the plan half, in order. A teardown's chart renders nothing, because what an uninstall
    /// removes is what the release holds. A drift check asks its question in place of a plan.
    /// </summary>
    public static IReadOnlyList<string> PlanningOf(BlueprintToolType tool, bool teardown = false, bool driftCheck = false) =>
        driftCheck ? [Init, Drift]
        : tool != BlueprintToolType.Helm ? [Init, Plan]
        : teardown ? [Init, Diff]
        : [Init, Render, Diff];

    /// <summary>
    /// The step whose report the apply half must match: the plan, or the diff. For a drift check, the drift step, and
    /// no apply half follows.
    /// </summary>
    public static string PlanningStepOf(BlueprintToolType tool, bool driftCheck = false) =>
        driftCheck ? Drift
        : tool == BlueprintToolType.Helm ? Diff
        : Plan;

    public static string ChangingStepOf(BlueprintToolType tool, bool teardown = false) =>
        tool == BlueprintToolType.Helm
            ? teardown ? Uninstall : Upgrade
            : teardown ? Destroy : Apply;

    /// <summary>
    /// The step after the change, which reads what the instance published. A teardown's ends the instance instead, and
    /// that step is the Orchestrator's.
    /// </summary>
    public static string ReadingStepOf(BlueprintToolType tool, bool teardown = false) =>
        teardown ? Decommission
        : tool == BlueprintToolType.Helm ? Status
        : Outputs;

    /// <summary>
    /// Whether the plan half works on <paramref name="stepKey"/>. The grace is not in it, because it is over before the
    /// half starts.
    /// </summary>
    public static bool IsInPlanHalf(string stepKey) =>
        stepKey is Resolve or Init or Plan or Render or Diff or Drift or Policy;

    public static bool IsInApplyHalf(string stepKey) =>
        stepKey is Apply or Outputs or Upgrade or Status or Destroy or Uninstall or Decommission;

    /// <summary>
    /// Whether <paramref name="stepKey"/> is the Orchestrator's own step. A half asks the Orchestrator for it, or
    /// leaves it to the Orchestrator. It never puts the step back, and never ends it for a failure of the tool.
    /// </summary>
    public static bool IsOrchestrators(string stepKey) =>
        stepKey is Grace or Resolve or Policy or Decommission;
}
