using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// What one level of an environment (its foundation, or one slot) was last found built as.
/// </summary>
/// <remarks>
/// Kept apart from the workload side's <c>ObservedState</c> because it compares against a different desired state and
/// has no artifact to carry.
/// </remarks>
public sealed class EnvironmentObservedState : ValueObject
{
    /// <summary>
    /// Nothing observed yet. A new value on each read, never a shared static: this is an EF owned type, and one value
    /// held by two owners corrupts both, because the change tracker cannot tell which owner a change belongs to.
    /// </summary>
    public static EnvironmentObservedState Nothing =>
        new(null, null, null, null, HealthStatus.Unknown, null);

    /// <summary>The environment version the level was last built from. Provenance.</summary>
    public EntityRef? EnvironmentVersionRef { get; private set; }

    /// <summary>What the level was last built from; null until built, and for a slot that builds nothing.</summary>
    public string? Signature { get; private set; }

    public EntityRef? BlueprintVersionRef { get; private set; }

    /// <summary>The values the substrate was found running with, canonicalised; null if none were reported.</summary>
    public string? InputsJson { get; private set; }

    public HealthStatus Health { get; private set; }

    /// <summary>Where the observation came from: an execution target reference or a reconciler name.</summary>
    public string? ReportedBy { get; private set; }

    // EF Core
    private EnvironmentObservedState() { }

    public EnvironmentObservedState(
        EntityRef? environmentVersionRef,
        string? signature,
        EntityRef? blueprintVersionRef,
        string? inputsJson,
        HealthStatus health,
        string? reportedBy)
    {
        if (!Enum.IsDefined(health))
            throw new OrchestratorDomainException($"Invalid health status '{health}'.");

        EnvironmentVersionRef = environmentVersionRef;
        Signature = signature;
        BlueprintVersionRef = blueprintVersionRef;
        InputsJson = ResolvedInputs.Canonical(inputsJson);
        Health = health;
        ReportedBy = reportedBy;
    }

    /// <summary>True when nothing has been realised here at all: the reconciler found no substrate.</summary>
    /// <remarks>
    /// Judged on the environment version alone, because an environment that attaches to an existing target has no
    /// blueprint version. Requiring one would report every attached environment as absent forever.
    /// </remarks>
    public bool IsAbsent => EnvironmentVersionRef is null;

    public EnvironmentObservedState WithHealth(HealthStatus health, string? reportedBy) =>
        new(EnvironmentVersionRef, Signature, BlueprintVersionRef, InputsJson, health, reportedBy);

    public override string ToString() =>
        IsAbsent
            ? "absent"
            : $"environment-version={EnvironmentVersionRef?.ToString() ?? "-"}, " +
              $"blueprint={BlueprintVersionRef?.ToString() ?? "-"}, " +
              $"inputs={InputsJson ?? "-"}, health={Health}";

    /// <summary>
    /// Whether what is built here is what <paramref name="desired"/> asks for: built from the same inputs, and running
    /// the same values. Health is not compared.
    /// </summary>
    /// <remarks>
    /// The environment version is not compared. A republish that changed another slot, or a declaration that builds
    /// nothing, leaves this level as it should be. The signature is the inputs the level's provision reads, so equal
    /// signatures mean there is nothing to rebuild.
    /// </remarks>
    public bool Matches(EnvironmentDesiredState desired)
    {
        ArgumentNullException.ThrowIfNull(desired);

        return Signature == desired.Signature
            && BlueprintVersionRef == desired.BlueprintVersionRef
            && InputsJson == desired.InputsJson;
    }

    /// <summary>What the foundation of <paramref name="version"/> is found as once a provision has built it.</summary>
    /// <remarks>
    /// Built from the provision's own version, not the instance's current desired state. A second publish can re-pin
    /// the instance while a provision runs, and the provision built what it was planned against, not what was asked for
    /// afterwards.
    /// </remarks>
    public static EnvironmentObservedState FoundationBuilt(
        Environments.EnvironmentVersion version, EnvironmentDesiredState desired) =>
        Built(version, version.FoundationBuildSignature(), desired);

    /// <summary>
    /// What <paramref name="slot"/> is found as once its slot level is built, or, for a slot that builds nothing of
    /// its own, once its foundation is.
    /// </summary>
    public static EnvironmentObservedState SlotBuilt(
        Environments.EnvironmentVersion version, Environments.SlotDefinition slot, EnvironmentDesiredState desired) =>
        Built(version, version.SlotBuildSignature(slot), desired);

    private static EnvironmentObservedState Built(
        Environments.EnvironmentVersion version,
        string? signature,
        EnvironmentDesiredState desired) =>
        new(EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id),
            signature,
            version.BlueprintVersionRef,
            // What the provision was handed, which is now what is running: a provision reports what it built.
            desired.InputsJson,
            // What the provision left behind is running as far as the build can tell. Whether it stays that way
            // is a reconciler's question, asked repeatedly; this is the one report the build can make.
            HealthStatus.Healthy,
            "provision");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return EnvironmentVersionRef;
        yield return Signature;
        yield return BlueprintVersionRef;
        yield return InputsJson;
        yield return Health;
    }
}
