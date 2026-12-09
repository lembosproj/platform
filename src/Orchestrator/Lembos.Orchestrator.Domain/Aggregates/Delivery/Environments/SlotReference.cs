using Lembos.Core;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>One concrete slot: a name within one environment.</summary>
/// <remarks>
/// A slot name means nothing on its own, since two environments may each declare <c>eu-west</c>. Anything that
/// points at a slot across environments points at this pair.
/// </remarks>
public sealed class SlotReference : ValueObject
{
    public EntityRef EnvironmentRef { get; private set; } = null!;

    /// <summary>Normalised.</summary>
    public string SlotName { get; private set; } = null!;

    // EF Core
    private SlotReference() { }

    public SlotReference(EntityRef environmentRef, string slotName)
    {
        ArgumentNullException.ThrowIfNull(environmentRef);

        if (environmentRef.Type != DeliveryEntityTypes.Environment)
        {
            throw new OrchestratorDomainException(
                $"A slot belongs to an environment, not to {Article.Before(environmentRef.Type)}.");
        }

        EnvironmentRef = environmentRef;
        SlotName = SlotDefinition.NormaliseName(slotName);
    }

    public static SlotReference In(Guid environmentId, string slotName) =>
        new(EntityRef.To(DeliveryEntityTypes.Environment, environmentId), slotName);

    public override string ToString() => $"{EnvironmentRef}/{SlotName}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return EnvironmentRef;
        yield return SlotName;
    }
}
