using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A slot dimension, such as <c>region</c>, that an environment blueprint version requires every slot to carry. The
/// version promises it to whatever runs on it as <c>environment.slot.dimensions.&lt;name&gt;</c> (ADR014).
/// </summary>
public sealed record DimensionDefinition
{
    public string Name { get; }

    public string? Description { get; }

    public DimensionDefinition(string name, string? description = null)
    {
        var trimmed = name.Trim();

        if (!SlotDimension.IsValidKey(trimmed))
        {
            throw new OrchestratorDomainException(
                $"'{name}' is not a dimension a slot can carry: 1-63 letters, digits, hyphens or underscores.");
        }

        Name = trimmed;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public override string ToString() => Description is null ? Name : $"{Name}:{Description}";
}
