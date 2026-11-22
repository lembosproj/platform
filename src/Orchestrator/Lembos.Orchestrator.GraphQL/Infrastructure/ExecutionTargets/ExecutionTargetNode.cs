using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

// A target is an interface with a type per type of target, each with its connection's fields, and its origin an
// interface with a type per origin (ADR011). A reader asks for each with a fragment, so a field one type lacks is never
// offered as null on another. A field inherited from an interface carries no permission, so each type resolves its own.

/// <summary>What every execution target resolves beyond its own row, whichever its type.</summary>
[InterfaceType<ExecutionTargetModel>]
public static partial class ExecutionTargetNode
{
    /// <summary>The group that owns an execution target.</summary>
    public static Task<GroupModel?> GetOwnerAsync([Parent] ExecutionTargetModel subject) =>
        throw new InvalidOperationException(
            $"{subject.GetType().Name} declares no 'owner' of its own; an inherited field carries no permission.");

    internal static async Task<GroupModel?> OwnerAsync(
        ExecutionTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(subject.OwnerId, cancellationToken);
}

/// <summary>An AWS account, in its partition, and the bucket its levels' state is kept in.</summary>
[ObjectType<AwsAccountTargetModel>]
public static partial class AwsAccountTargetNode
{
    /// <inheritdoc cref="ExecutionTargetNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AwsAccountTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        ExecutionTargetNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>An Azure subscription, in its cloud.</summary>
[ObjectType<AzureSubscriptionTargetModel>]
public static partial class AzureSubscriptionTargetNode
{
    /// <inheritdoc cref="ExecutionTargetNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AzureSubscriptionTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        ExecutionTargetNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<CloudflareAccountTargetModel>]
public static partial class CloudflareAccountTargetNode
{
    /// <inheritdoc cref="ExecutionTargetNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] CloudflareAccountTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        ExecutionTargetNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A GCP project, in its universe.</summary>
[ObjectType<GcpProjectTargetModel>]
public static partial class GcpProjectTargetNode
{
    /// <inheritdoc cref="ExecutionTargetNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GcpProjectTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        ExecutionTargetNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A Kubernetes cluster and, when an environment blueprint built it on EKS, which EKS cluster.</summary>
[ObjectType<KubernetesClusterTargetModel>]
public static partial class KubernetesClusterTargetNode
{
    /// <inheritdoc cref="ExecutionTargetNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] KubernetesClusterTargetModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        ExecutionTargetNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>How a target came to be. Read with a fragment per origin.</summary>
[InterfaceType<TargetOriginModel>]
public static partial class TargetOriginNode;

/// <summary>Somebody registered the target. This resolves the credential it names, beyond its id.</summary>
[ObjectType<RegisteredOriginModel>]
public static partial class RegisteredOriginNode
{
    [FieldPermission(PermissionNames.InfrastructureCredentialsRead)]
    public static async Task<CredentialModel?> GetCredentialAsync(
        [Parent] RegisteredOriginModel subject,
        ICredentialByIdDataLoader credentialById,
        CancellationToken cancellationToken) =>
        await credentialById.LoadAsync(subject.CredentialId, cancellationToken);
}

/// <summary>An environment blueprint built it.</summary>
[ObjectType<GeneratedOriginModel>]
public static partial class GeneratedOriginNode;
