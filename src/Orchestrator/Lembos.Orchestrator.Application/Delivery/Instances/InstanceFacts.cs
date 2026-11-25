using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// The facts that input values and policy are worked out from, for the work a tool does on one instance. They are what
/// the work is on and where, the blueprint and versions it was asked with, and the configuration its first step worked
/// out.
/// </summary>
/// <remarks>
/// Built from an instance step group and its <see cref="ResolveConfigurationReport"/>, so its input values and its
/// policy facts are worked out from the same facts (ADR012).
/// </remarks>
/// <param name="SubjectRef">
/// The component or resource for a workload. The environment instance for one of an environment's levels.
/// </param>
/// <param name="ToolContext">
/// The tool's state and providers, or its release. Null until the configuration is worked out.
/// </param>
/// <param name="InstanceRef">
/// The instance the work is for, whose marks it carries; null for a placement's group not bound to one yet.
/// </param>
internal sealed record InstanceFacts(
    InstanceType InstanceType,
    EntityRef SubjectRef,
    EntityRef EnvironmentRef,
    EntityRef? EnvironmentVersionRef,
    string SlotName,
    EntityRef BlueprintVersionRef,
    BlueprintToolType Tool,
    EntityRef? ExecutionTargetRef,
    ToolContext? ToolContext,
    EntityRef? ArtifactRef,
    EntityRef? SpecVersionRef,
    InstanceOperation Operation,
    bool IsRollback,
    EntityRef? InstanceRef = null)
{
    public bool IsEnvironmentLevel => InstanceType is InstanceType.Foundation or InstanceType.Slot;

    public bool IsPlaced => InstanceType is InstanceType.Component or InstanceType.Resource;

    /// <summary>
    /// A workflow's instance step group, with what its first step resolved, if anything. Only a release step group
    /// deploys a build, or returns to an earlier one, and only a teardown step group destroys.
    /// </summary>
    public static InstanceFacts Of(InstanceWorkflow workflow, InstanceStepGroup group, ResolveConfigurationReport? resolved)
    {
        var (artifactRef, isRollback) = group is ReleaseStepGroup release
            ? (release.ArtifactRef, release.IsRollback)
            : (null, false);

        return new InstanceFacts(
            group.Level,
            group.Level is InstanceType.Component or InstanceType.Resource ? workflow.Subject : group.RequireInstance(),
            group.EnvironmentRef, group.EnvironmentVersionRef, group.SlotName, group.BlueprintVersionRef, group.Tool,
            resolved?.ExecutionTargetRef, resolved?.ToolContext, artifactRef, group.SpecVersionRef,
            group is TeardownStepGroup ? InstanceOperation.Destroy : InstanceOperation.Apply, isRollback, group.InstanceRef);
    }

    /// <summary>
    /// A placement as it stands, asked what its module would be called with now: its desired versions, worked out
    /// against the target and the tool context its standing deployment was made with.
    /// </summary>
    public static InstanceFacts OfStanding(WorkloadInstance instance, Deployment standing) =>
        new(
            instance.Type, instance.SubjectRef, instance.EnvironmentRef, instance.Desired.EnvironmentVersionRef,
            instance.SlotName, instance.Desired.BlueprintVersionRef, standing.ToolType, standing.ExecutionTargetRef,
            standing.ToolContext, instance.Desired.ArtifactRef, instance.Desired.InstanceSpecVersionRef, InstanceOperation.Apply,
            IsRollback: false, instance.ToRef());
}
