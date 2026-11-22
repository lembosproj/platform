using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// The pinned versions an instance should be running: one blueprint version, one artifact, the values they resolved
/// to, and the spec version that produced the intent. Every element is an explicit pin, never "whatever is latest".
/// </summary>
public sealed class DesiredState : ValueObject
{
    public EntityRef BlueprintVersionRef { get; private set; } = null!;

    /// <summary>The artifact to run; null for a resource instance, which is provisioned from a blueprint.</summary>
    public EntityRef? ArtifactRef { get; private set; }

    /// <summary>
    /// The spec version this intent came from, kept so "which declaration produced this" can still be answered after
    /// the spec is revised.
    /// </summary>
    public EntityRef? InstanceSpecVersionRef { get; private set; }

    /// <summary>
    /// The environment version this was resolved against. It answers "why these values" after the environment is
    /// republished.
    /// </summary>
    public EntityRef? EnvironmentVersionRef { get; private set; }

    /// <summary>
    /// The values this instance should be running with, resolved and canonicalised. Null when nothing has been
    /// resolved yet, which is a real state rather than missing data.
    /// </summary>
    /// <remarks>
    /// Not redundant with <see cref="InstanceSpecVersionRef"/>. That names the declaration. This is what the
    /// declaration <i>came to</i> in this environment, after every reference, template and derivation was resolved
    /// against this environment's outputs, slot, artifact and provisioning outputs. A spec version is
    /// environment-agnostic, so it cannot say what <c>ingress.host</c> became in <c>payments/prod</c>.
    /// </remarks>
    public string? InputsJson { get; private set; }

    // EF Core
    private DesiredState() { }

    public DesiredState(
        EntityRef blueprintVersionRef,
        EntityRef? artifactRef,
        EntityRef? instanceSpecVersionRef,
        EntityRef? environmentVersionRef,
        string? inputsJson)
    {
        if (blueprintVersionRef is null)
            throw new OrchestratorDomainException("A desired state must pin a blueprint version.");

        RequireType(blueprintVersionRef, InfrastructureEntityTypes.BlueprintVersion);
        RequireType(artifactRef, InfrastructureEntityTypes.Artifact);
        RequireType(instanceSpecVersionRef, InstanceSpecs.InstanceSpecVersion.SpecVersionRefType);
        RequireType(environmentVersionRef, DeliveryEntityTypes.EnvironmentVersion);

        BlueprintVersionRef = blueprintVersionRef;
        ArtifactRef = artifactRef;
        InstanceSpecVersionRef = instanceSpecVersionRef;
        EnvironmentVersionRef = environmentVersionRef;
        InputsJson = ResolvedInputs.Canonical(inputsJson);
    }

    /// <summary>Returns a copy with a different artifact — what a deployment of new code changes.</summary>
    public DesiredState WithArtifact(EntityRef artifactRef) =>
        new(BlueprintVersionRef, artifactRef, InstanceSpecVersionRef, EnvironmentVersionRef, InputsJson);

    /// <summary>Returns a copy running with different values — what a re-resolution changes.</summary>
    public DesiredState WithInputs(string? inputsJson) =>
        new(BlueprintVersionRef, ArtifactRef, InstanceSpecVersionRef, EnvironmentVersionRef, inputsJson);

    public override string ToString() =>
        $"blueprint={BlueprintVersionRef}, artifact={ArtifactRef?.ToString() ?? "-"}, inputs={InputsJson ?? "-"}";

    private static void RequireType(EntityRef? reference, string expectedType)
    {
        if (reference is not null && reference.Type != expectedType)
        {
            throw new OrchestratorDomainException(
                $"Expected a '{expectedType}' reference but got '{reference.Type}'.");
        }
    }

    /// <summary>
    /// Whether this records exactly the same thing as <paramref name="other"/>, provenance included.
    /// </summary>
    /// <remarks>
    /// Not <c>==</c>: equality ignores <see cref="InstanceSpecVersionRef"/> and <see cref="EnvironmentVersionRef"/>, so
    /// an aggregate that asked it whether to write would never store a change that is only provenance.
    /// </remarks>
    public bool IsIdenticalTo(DesiredState other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return this == other
            && InstanceSpecVersionRef == other.InstanceSpecVersionRef
            && EnvironmentVersionRef == other.EnvironmentVersionRef;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BlueprintVersionRef;
        yield return ArtifactRef;
        yield return InputsJson;

        // InstanceSpecVersionRef and EnvironmentVersionRef are deliberately excluded. They record *why*
        // the pins are what they are — provenance — and two states that pin identical versions are
        // not in drift just because the reasoning was recorded differently. Including them would make
        // republishing a spec that resolved to the same blueprint look like drift.
        //
        // Note the environment layer decides this the other way: EnvironmentDesiredState *does*
        // compare its version ref, because there the version is the thing being realised rather than
        // an explanation of pins taken from elsewhere.
    }
}
