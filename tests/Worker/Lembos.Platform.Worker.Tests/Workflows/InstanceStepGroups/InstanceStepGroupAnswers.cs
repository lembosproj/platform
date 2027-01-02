using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// An instance step group as the Orchestrator answers for it, its steps standing as a test gives them.
/// </summary>
internal static class InstanceStepGroupAnswers
{
    /// <summary>The group's own key, which names its instance: here a slot's, never a fixed word.</summary>
    public const string GroupKey = "slot-eu-west-1a";

    public static GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution Step(
        string key, StepStatus status, string? error = null, bool resolved = false) =>
        new(
            Guid.CreateVersion7(),
            key,
            WorkflowStepType.Init,
            status,
            error,
            reason: null,
            // What a resolution reports is read only for being there: what it resolved to is the preparation's to read.
            resolved
                ? new GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_Report_ResolveConfigurationReport(
                    WorkflowStepType.ResolveConfiguration, Guid.CreateVersion7(), toolContext: null!)
                : null);

    /// <summary>The attempt holding one group, as <c>GetInstanceStepGroup</c> answers for it.</summary>
    public static GetInstanceStepGroup_WorkflowAttempt_ProvisionWorkflow Attempt(
        InstanceStepGroupRequest request,
        IReadOnlyList<GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution> steps,
        BlueprintToolType tool = BlueprintToolType.Terraform,
        bool preview = false,
        AttemptStatus attempt = AttemptStatus.Running,
        bool isStopping = false,
        Guid? groupExecutionId = null) =>
        new(
            request.WorkflowId,
            "environment",
            Guid.CreateVersion7(),
            [
                new GetInstanceStepGroup_WorkflowAttempt_Attempts_Attempt(request.Attempt - 1, AttemptStatus.Failed),
                new GetInstanceStepGroup_WorkflowAttempt_Attempts_Attempt(request.Attempt, attempt)
            ],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Groups_GateStepGroup("gate", StepGroupType.Gate),
                preview
                    ? new GetInstanceStepGroup_WorkflowAttempt_Groups_PreviewStepGroup(
                        GroupKey, StepGroupType.Preview, InstanceType.Slot, Guid.CreateVersion7(), Guid.CreateVersion7(),
                        "eu-west-1a", tool, Guid.CreateVersion7(), Guid.CreateVersion7(), specVersionId: null)
                    : new GetInstanceStepGroup_WorkflowAttempt_Groups_ProvisionStepGroup(
                        GroupKey, StepGroupType.Provision, InstanceType.Slot, Guid.CreateVersion7(), Guid.CreateVersion7(),
                        "eu-west-1a", tool, Guid.CreateVersion7(), Guid.CreateVersion7(), specVersionId: null)
            ],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Executions_GroupExecution(
                    groupExecutionId ?? request.GroupExecutionId, GroupKey, interruptions: 0, isStopping, imports: [], steps)
            ]);

    /// <summary>
    /// The attempt of a teardown holding one group, as <c>GetInstanceStepGroup</c> answers for it: a resource's
    /// placement with a grace.
    /// </summary>
    public static GetInstanceStepGroup_WorkflowAttempt_TeardownWorkflow TeardownAttempt(
        InstanceStepGroupRequest request,
        IReadOnlyList<GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution> steps,
        BlueprintToolType tool = BlueprintToolType.Terraform) =>
        new(
            request.WorkflowId,
            "resource",
            Guid.CreateVersion7(),
            [new GetInstanceStepGroup_WorkflowAttempt_Attempts_Attempt(request.Attempt, AttemptStatus.Running)],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Groups_GateStepGroup("gate", StepGroupType.Gate),
                new GetInstanceStepGroup_WorkflowAttempt_Groups_TeardownStepGroup(
                    GroupKey, StepGroupType.Teardown, InstanceType.Resource, Guid.CreateVersion7(), Guid.CreateVersion7(), "eu-west-1a", tool,
                    Guid.CreateVersion7(), environmentVersionId: null, specVersionId: null, TimeSpan.FromHours(1),
                    snapshotBeforeDestroy: true)
            ],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Executions_GroupExecution(
                    request.GroupExecutionId, GroupKey, interruptions: 0, isStopping: false, imports: [], steps)
            ]);

    /// <summary>The attempt of a release workflow at one placement: the version in force redeployed, or a rollback.</summary>
    public static GetInstanceStepGroup_WorkflowAttempt_ReleaseWorkflow ReleaseAttempt(
        InstanceStepGroupRequest request, bool redeploys, params (string Key, StepStatus Status)[] standing) =>
        new(
            request.WorkflowId,
            "component",
            Guid.CreateVersion7(),
            [new GetInstanceStepGroup_WorkflowAttempt_Attempts_Attempt(request.Attempt, AttemptStatus.Running)],
            redeploys,
            [
                new GetInstanceStepGroup_WorkflowAttempt_Groups_ReleaseStepGroup(
                    GroupKey, StepGroupType.Release, InstanceType.Component, Guid.CreateVersion7(), Guid.CreateVersion7(),
                    "eu-west-1a", BlueprintToolType.Helm, Guid.CreateVersion7(), environmentVersionId: null,
                    specVersionId: null, artifactId: Guid.CreateVersion7())
            ],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Executions_GroupExecution(
                    request.GroupExecutionId, GroupKey, interruptions: 0, isStopping: false, imports: [],
                    Steps(BlueprintToolType.Helm, standing))
            ]);

    /// <summary>
    /// The attempt of a drift check holding one group, as <c>GetInstanceStepGroup</c> answers for it: a resource's
    /// placement, its steps resolve, init and drift.
    /// </summary>
    public static GetInstanceStepGroup_WorkflowAttempt_DriftCheckWorkflow DriftCheckAttempt(
        InstanceStepGroupRequest request, params (string Key, StepStatus Status)[] standing) =>
        new(
            request.WorkflowId,
            "resource",
            Guid.CreateVersion7(),
            [new GetInstanceStepGroup_WorkflowAttempt_Attempts_Attempt(request.Attempt, AttemptStatus.Running)],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Groups_DriftCheckStepGroup(
                    GroupKey, StepGroupType.DriftCheck, InstanceType.Resource, Guid.CreateVersion7(), Guid.CreateVersion7(),
                    "eu-west-1a", BlueprintToolType.Terraform, Guid.CreateVersion7(), environmentVersionId: null,
                    specVersionId: null)
            ],
            [
                new GetInstanceStepGroup_WorkflowAttempt_Executions_GroupExecution(
                    request.GroupExecutionId, GroupKey, interruptions: 0, isStopping: false, imports: [],
                    StandingAs([StepKeys.Resolve, StepKeys.Init, StepKeys.Drift], standing))
            ]);

    /// <summary>The group as the worker reads it.</summary>
    public static InstanceStepGroupSnapshot? Read(
        InstanceStepGroupRequest request,
        IReadOnlyList<GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution> steps,
        BlueprintToolType tool = BlueprintToolType.Terraform,
        bool preview = false,
        AttemptStatus attempt = AttemptStatus.Running,
        bool isStopping = false,
        Guid? groupExecutionId = null) =>
        InstanceStepGroupSnapshot.Of(
            request, Attempt(request, steps, tool, preview, attempt, isStopping, groupExecutionId));

    /// <summary>A teardown group as the worker reads it.</summary>
    public static InstanceStepGroupSnapshot? ReadTeardown(
        InstanceStepGroupRequest request,
        IReadOnlyList<GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution> steps,
        BlueprintToolType tool = BlueprintToolType.Terraform) =>
        InstanceStepGroupSnapshot.Of(request, TeardownAttempt(request, steps, tool));

    /// <summary>Each step of a tool's group, in the Orchestrator's order, standing as given or pending.</summary>
    public static GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution[] Steps(
        BlueprintToolType tool, params (string Key, StepStatus Status)[] standing)
    {
        string[] keys = tool == BlueprintToolType.Helm
            ?
            [
                StepKeys.Resolve, StepKeys.Init, StepKeys.Render, StepKeys.Diff, StepKeys.Policy, StepKeys.Upgrade,
                StepKeys.Status
            ]
            :
            [
                StepKeys.Resolve, StepKeys.Init, StepKeys.Plan, StepKeys.Policy, StepKeys.Apply, StepKeys.Outputs
            ];

        return StandingAs(keys, standing);
    }

    /// <summary>
    /// Each step of a tool's teardown group, in the Orchestrator's order, standing as given or pending. Its grace has
    /// passed, as it always has once either half runs.
    /// </summary>
    public static GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution[] TeardownSteps(
        BlueprintToolType tool, params (string Key, StepStatus Status)[] standing)
    {
        string[] keys = tool == BlueprintToolType.Helm
            ?
            [
                StepKeys.Grace, StepKeys.Resolve, StepKeys.Init, StepKeys.Diff, StepKeys.Policy, StepKeys.Uninstall,
                StepKeys.Decommission
            ]
            :
            [
                StepKeys.Grace, StepKeys.Resolve, StepKeys.Init, StepKeys.Plan, StepKeys.Policy, StepKeys.Destroy,
                StepKeys.Decommission
            ];

        return StandingAs(keys, [(StepKeys.Grace, StepStatus.Succeeded), .. standing]);
    }

    private static GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution[] StandingAs(
        string[] keys, (string Key, StepStatus Status)[] standing) =>
    [
        .. keys.Select(key =>
        {
            var status = standing.FirstOrDefault(step => step.Key == key) is { Key: not null } given
                ? given.Status
                : StepStatus.Pending;

            return Step(key, status, resolved: key == StepKeys.Resolve && status == StepStatus.Succeeded);
        })
    ];
}
