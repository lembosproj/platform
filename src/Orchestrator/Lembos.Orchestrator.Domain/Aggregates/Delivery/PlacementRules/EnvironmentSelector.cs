using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// Which environments a <see cref="PlacementRule"/> covers. Every field is optional, and an unset field means "any",
/// so an empty selector matches every environment.
/// </summary>
/// <remarks>
/// It selects environments, never slots. The spec's <c>PlacementIntent</c> names the slots, and the rule's
/// <see cref="PlacementRule.AllowedSlots"/> caps them. A second mechanism here could disagree with them.
/// </remarks>
public sealed class EnvironmentSelector : ValueObject
{
    /// <summary>
    /// Matches any environment. A new instance on each call, not a shared static, because this is an EF owned type and
    /// one instance shared between owners corrupts both.
    /// </summary>
    public static EnvironmentSelector Any => new(null, null, null);

    /// <summary>One named environment: the narrowest form.</summary>
    public EntityRef? EnvironmentRef { get; private set; }

    public EnvironmentType? EnvironmentType { get; private set; }

    public EnvironmentStage? Stage { get; private set; }

    // EF Core
    private EnvironmentSelector() { }

    public EnvironmentSelector(
        EntityRef? environmentRef,
        EnvironmentType? environmentType,
        EnvironmentStage? stage)
    {
        if (environmentRef is not null && environmentRef.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException(
                $"An environment selector may only name an environment, not '{environmentRef.Type}'.");
        if (environmentType is not null && !Enum.IsDefined(environmentType.Value))
            throw new OrchestratorDomainException($"Invalid environment type '{environmentType}'.");

        EnvironmentRef = environmentRef;
        EnvironmentType = environmentType;
        Stage = stage;
    }

    public bool IsUnrestricted => EnvironmentRef is null && EnvironmentType is null && Stage is null;

    public bool Matches(EntityRef environmentRef, EnvironmentType environmentType, EnvironmentStage stage)
    {
        ArgumentNullException.ThrowIfNull(environmentRef);

        if (EnvironmentRef is not null && EnvironmentRef != environmentRef)
            return false;
        if (EnvironmentType is not null && EnvironmentType != environmentType)
            return false;

        return Stage is null || Stage == stage;
    }

    /// <summary>
    /// How narrow this selector is. Naming one environment outweighs both other fields together, because a rule about a
    /// specific environment is an answer, and a rule about a class of them is a default.
    /// </summary>
    public int Specificity =>
        (EnvironmentRef is null ? 0 : 4)
        + (Stage is null ? 0 : 2)
        + (EnvironmentType is null ? 0 : 1);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return EnvironmentRef;
        yield return EnvironmentType;
        yield return Stage;
    }
}
