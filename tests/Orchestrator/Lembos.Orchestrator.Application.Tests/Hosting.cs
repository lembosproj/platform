using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests;

/// <summary>An environment's targets as most tests name them: one account, under its provider's own key.</summary>
internal static class Hosting
{
    internal static IReadOnlyList<EnvironmentTarget> On(EntityRef target, ExecutionTargetType type = ExecutionTargetType.AwsAccount) =>
        [Entry(target, type)];

    internal static EnvironmentTarget Entry(EntityRef target, ExecutionTargetType type = ExecutionTargetType.AwsAccount) =>
        new(target, type);
}
