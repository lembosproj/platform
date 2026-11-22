using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

// What a step reaches a target with: an interface, and one type per material with only that material's fields, so a
// reader matches the one it can use rather than looking keys up in a map. Each implementation is registered here, as an
// interface knows nothing of the types a reader may meet.

/// <summary>
/// Short-lived material a step reaches a target with, and when it stops working. Read with a fragment per material.
/// </summary>
[InterfaceType<ExecutionTargetSession>]
public static partial class ExecutionTargetSessionNode;

[ObjectType<AwsSession>]
public static partial class AwsSessionNode;

[ObjectType<KubeconfigSession>]
public static partial class KubeconfigSessionNode;

[ObjectType<KubeTokenSession>]
public static partial class KubeTokenSessionNode;

[ObjectType<KubeClientCertificateSession>]
public static partial class KubeClientCertificateSessionNode;

[ObjectType<CloudflareSession>]
public static partial class CloudflareSessionNode;

[ObjectType<AzureAmbientSession>]
public static partial class AzureAmbientSessionNode;

[ObjectType<GcpAmbientSession>]
public static partial class GcpAmbientSessionNode;

[ObjectType<GcpTokenSession>]
public static partial class GcpTokenSessionNode;

[ObjectType<AzureServicePrincipalSession>]
public static partial class AzureServicePrincipalSessionNode;
