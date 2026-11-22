using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal static class InputValueProjection
{
    internal static InputValueDto Map(InputValue value) =>
        new(value.Name, ValueExpressionProjection.Model(value.Expression));
}
