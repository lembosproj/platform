using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// What is actually running, as last reported by the execution plane.
/// </summary>
/// <remarks>
/// Health is kept apart from the version pins because it changes without any deployment: a pod can start failing an
/// hour after a successful rollout.
/// </remarks>
public sealed class ObservedState : ValueObject
{
    /// <summary>
    /// Nothing observed yet. A new value on each read, never a shared static: this is an EF owned type, and one value
    /// held by two workload instances corrupts both, because the change tracker cannot tell which owner a change
    /// belongs to.
    /// </summary>
    public static ObservedState Nothing => new(null, null, null, HealthStatus.Unknown, null);

    public EntityRef? BlueprintVersionRef { get; private set; }
    public EntityRef? ArtifactRef { get; private set; }

    /// <summary>The values this instance was found running with, canonicalised; null when none were reported.</summary>
    public string? InputsJson { get; private set; }

    public HealthStatus Health { get; private set; }

    /// <summary>Where the observation came from: an execution target reference or a reconciler name.</summary>
    public string? ReportedBy { get; private set; }

    // EF Core
    private ObservedState() { }

    public ObservedState(
        EntityRef? blueprintVersionRef,
        EntityRef? artifactRef,
        string? inputsJson,
        HealthStatus health,
        string? reportedBy)
    {
        if (!Enum.IsDefined(health))
            throw new OrchestratorDomainException($"Invalid health status '{health}'.");

        BlueprintVersionRef = blueprintVersionRef;
        ArtifactRef = artifactRef;
        InputsJson = ResolvedInputs.Canonical(inputsJson);
        Health = health;
        ReportedBy = reportedBy;
    }

    /// <summary>
    /// True when nothing has been observed running at all. Judged on the pins alone: a workload scaled to nothing is
    /// present.
    /// </summary>
    public bool IsAbsent => ArtifactRef is null && BlueprintVersionRef is null;

    public ObservedState WithHealth(HealthStatus health, string? reportedBy) =>
        new(BlueprintVersionRef, ArtifactRef, InputsJson, health, reportedBy);

    public override string ToString() =>
        IsAbsent
            ? "absent"
            : $"blueprint={BlueprintVersionRef?.ToString() ?? "-"}, " +
              $"artifact={ArtifactRef?.ToString() ?? "-"}, inputs={InputsJson ?? "-"}, health={Health}";

    /// <summary>
    /// Whether what is running here is what <paramref name="desired"/> asks for: the same pins and the same values.
    /// Health is not compared.
    /// </summary>
    public bool Matches(DesiredState desired)
    {
        ArgumentNullException.ThrowIfNull(desired);

        return BlueprintVersionRef == desired.BlueprintVersionRef
            && ArtifactRef == desired.ArtifactRef
            && InputsJson == desired.InputsJson;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BlueprintVersionRef;
        yield return ArtifactRef;
        yield return InputsJson;
        yield return Health;
    }
}
