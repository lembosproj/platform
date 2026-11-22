using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// The pinned versions one level of an environment (its foundation, or one slot) should be built from: one
/// environment version, what that level is built from, the blueprint version that builds it, and the values it should
/// run with.
/// </summary>
/// <remarks>
/// Whether a level is out of date is judged by its build <see cref="Signature"/>, not by the environment version. A
/// version describes the foundation and every slot, so a change to one slot would otherwise put every other slot out
/// of date.
/// </remarks>
public sealed class EnvironmentDesiredState : ValueObject
{
    /// <summary>
    /// The environment version this level was resolved from. It is provenance: which declaration asked for this.
    /// Being out of date is judged by <see cref="Signature"/>, which says what that declaration asks to be
    /// <i>built</i>.
    /// </summary>
    public EntityRef EnvironmentVersionRef { get; private set; } = null!;

    /// <summary>
    /// What this level should be built from: the foundation's
    /// <see cref="Environments.EnvironmentVersion.FoundationBuildSignature"/>, or a slot's
    /// <see cref="Environments.EnvironmentVersion.SlotBuildSignature"/>. Null for a slot that builds nothing of its
    /// own, which is live once its foundation is built.
    /// </summary>
    public string? Signature { get; private set; }

    /// <summary>
    /// The blueprint version that provisions the substrate. Null when the environment attaches to a target somebody
    /// else registered instead of creating one. That is a real arrangement, not missing data.
    /// </summary>
    public EntityRef? BlueprintVersionRef { get; private set; }

    /// <summary>The values the substrate should be running with, resolved for this slot and canonicalised.</summary>
    public string? InputsJson { get; private set; }

    // EF Core
    private EnvironmentDesiredState() { }

    public EnvironmentDesiredState(
        EntityRef environmentVersionRef,
        string? signature,
        EntityRef? blueprintVersionRef,
        string? inputsJson)
    {
        if (environmentVersionRef is null)
            throw new OrchestratorDomainException("A desired state must pin an environment version.");

        RequireType(environmentVersionRef, DeliveryEntityTypes.EnvironmentVersion);
        RequireType(blueprintVersionRef, InfrastructureEntityTypes.BlueprintVersion);

        EnvironmentVersionRef = environmentVersionRef;
        Signature = signature;
        BlueprintVersionRef = blueprintVersionRef;
        InputsJson = ResolvedInputs.Canonical(inputsJson);
    }

    /// <summary>
    /// What one slot of <paramref name="version"/> asks to be: the version, what its slot level is built from, and the
    /// blueprint that builds it.
    /// </summary>
    public static EnvironmentDesiredState For(
        Environments.EnvironmentVersion version,
        Environments.SlotDefinition slot,
        string? inputsJson = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(slot);

        return new EnvironmentDesiredState(
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id),
            version.SlotBuildSignature(slot),
            version.BlueprintVersionRef,
            inputsJson);
    }

    /// <summary>What the foundation of <paramref name="version"/> asks to be.</summary>
    public static EnvironmentDesiredState ForFoundation(Environments.EnvironmentVersion version, string? inputsJson = null)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new EnvironmentDesiredState(
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id),
            version.FoundationBuildSignature(),
            version.BlueprintVersionRef,
            inputsJson);
    }

    /// <summary>Returns a copy with different values — what a re-resolution changes.</summary>
    public EnvironmentDesiredState WithInputs(string? inputsJson) =>
        new(EnvironmentVersionRef, Signature, BlueprintVersionRef, inputsJson);

    public override string ToString() =>
        $"environment-version={EnvironmentVersionRef}, " +
        $"blueprint={BlueprintVersionRef?.ToString() ?? "-"}, inputs={InputsJson ?? "-"}";

    private static void RequireType(EntityRef? reference, string expectedType)
    {
        if (reference is not null && reference.Type != expectedType)
        {
            throw new OrchestratorDomainException(
                $"Expected a '{expectedType}' reference but got '{reference.Type}'.");
        }
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return EnvironmentVersionRef;
        yield return Signature;
        yield return BlueprintVersionRef;
        yield return InputsJson;
    }
}
