using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <summary>The pins on desired state, resolved from ids to things a reader can recognise.</summary>
[ObjectType<DesiredStateDto>]
public static partial class DesiredStateNode
{
    /// <summary>The build this placement says should be running here.</summary>
    /// <remarks>
    /// This is the intent. A deployment's artifact is what an attempt carried. The two differ while a rollout is
    /// pending or has failed.
    /// </remarks>
    [FieldPermission(PermissionNames.InfrastructureArtifactsRead)]
    public static async Task<ArtifactModel?> GetArtifactAsync(
        [Parent] DesiredStateDto desired,
        IArtifactByIdDataLoader artifactById,
        CancellationToken cancellationToken) =>
        desired.ArtifactId is { } id ? await artifactById.LoadAsync(id, cancellationToken) : null;

    /// <summary>
    /// The tag of the blueprint version this placement says should be deployed here. Null when that version is gone.
    /// </summary>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<string?> GetBlueprintVersionTagAsync(
        [Parent] DesiredStateDto desired,
        IBlueprintVersionTagByIdDataLoader blueprintVersionTagById,
        CancellationToken cancellationToken) =>
        await blueprintVersionTagById.LoadAsync(desired.BlueprintVersionId, cancellationToken);

    /// <summary>
    /// The tag of the spec version that placed it. Null when it was placed by hand or the version is gone.
    /// </summary>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<string?> GetSpecVersionTagAsync(
        [Parent] DesiredStateDto desired,
        IInstanceSpecVersionByIdDataLoader specVersionById,
        CancellationToken cancellationToken) =>
        desired.InstanceSpecVersionId is { } id ? (await specVersionById.LoadAsync(id, cancellationToken))?.VersionTag : null;

    /// <summary>
    /// The tag of the environment version it was placed against. Null when none was recorded.
    /// </summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static async Task<string?> GetEnvironmentVersionTagAsync(
        [Parent] DesiredStateDto desired,
        IEnvironmentVersionTagByIdDataLoader environmentVersionTagById,
        CancellationToken cancellationToken) =>
        desired.EnvironmentVersionId is { } id ? await environmentVersionTagById.LoadAsync(id, cancellationToken) : null;
}

/// <summary>The same pins on the observed side, so drift reads as a comparison of names.</summary>
[ObjectType<ObservedStateDto>]
public static partial class ObservedStateNode
{
    /// <summary>The build the execution plane last reported running.</summary>
    [FieldPermission(PermissionNames.InfrastructureArtifactsRead)]
    public static async Task<ArtifactModel?> GetArtifactAsync(
        [Parent] ObservedStateDto observed,
        IArtifactByIdDataLoader artifactById,
        CancellationToken cancellationToken) =>
        observed.ArtifactId is { } id ? await artifactById.LoadAsync(id, cancellationToken) : null;

    /// <summary>The tag of the blueprint version last reported as deployed. Null when nothing has reported.</summary>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<string?> GetBlueprintVersionTagAsync(
        [Parent] ObservedStateDto observed,
        IBlueprintVersionTagByIdDataLoader blueprintVersionTagById,
        CancellationToken cancellationToken) =>
        observed.BlueprintVersionId is { } id ? await blueprintVersionTagById.LoadAsync(id, cancellationToken) : null;
}

/// <summary>What was deployed at an instance, with the build it ran resolved rather than only its id.</summary>
[ObjectType<DeploymentDto>]
public static partial class DeploymentNode
{
    /// <summary>The build a component's deployment ran; null for any other deployment.</summary>
    [FieldPermission(PermissionNames.InfrastructureArtifactsRead)]
    public static async Task<ArtifactModel?> GetArtifactAsync(
        [Parent] DeploymentDto deployment,
        IArtifactByIdDataLoader artifactById,
        CancellationToken cancellationToken) =>
        deployment.ArtifactId is { } id ? await artifactById.LoadAsync(id, cancellationToken) : null;

    /// <summary>The tag of the spec version it ran with. Null when it had none or the version is gone.</summary>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<string?> GetSpecVersionTagAsync(
        [Parent] DeploymentDto deployment,
        IInstanceSpecVersionByIdDataLoader specVersionById,
        CancellationToken cancellationToken) =>
        deployment.SpecVersionId is { } id ? (await specVersionById.LoadAsync(id, cancellationToken))?.VersionTag : null;

    /// <summary>
    /// The work that made it: which workflow, which attempt, which group. A page uses it to open that work where it is
    /// followed. Null when that work is gone.
    /// </summary>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static async Task<GroupExecutionSummaryDto?> GetMadeByAsync(
        [Parent] DeploymentDto deployment,
        IGroupExecutionSummaryByIdDataLoader groupExecutionSummaryById,
        CancellationToken cancellationToken) =>
        deployment.GroupExecutionId is { } id ? await groupExecutionSummaryById.LoadAsync(id, cancellationToken) : null;
}
