using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <summary>Resolves the target of a provider configuration that a module was given, not only its id.</summary>
[ObjectType<ProviderTargetDto>]
public static partial class ProviderTargetNode
{
    [FieldPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
    public static async Task<ExecutionTargetModel?> GetTargetAsync(
        [Parent] ProviderTargetDto provider,
        IExecutionTargetByIdDataLoader executionTargetById,
        CancellationToken cancellationToken) =>
        await executionTargetById.LoadAsync(provider.TargetId, cancellationToken);
}
