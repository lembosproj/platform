using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery;

/// <summary>The facts an input value may read, gathered for one instance in one place.</summary>
/// <remarks>
/// Every name here is one that <c>ValueVocabulary</c> admits, so a reference is checked when a version is published,
/// not found at deployment. It holds values already read, not repositories, so resolution stays a pure function.
/// </remarks>
public sealed record ResolutionContext
{
    /// <summary>
    /// The component or resource being realised, read under <c>component.*</c> or <c>resource.*</c>. Null for a
    /// provision that builds one of an environment's levels.
    /// </summary>
    public required SubjectIdentity? Subject { get; init; }

    public required EnvironmentIdentity Environment { get; init; }

    public required string SlotName { get; init; }

    /// <summary>
    /// Read by a spec or an environment version as <c>environment.slot.dimensions.&lt;key&gt;</c>, and by a blueprint
    /// only as a whole, through the <c>slotDimensions</c> derivation.
    /// </summary>
    public IReadOnlyDictionary<string, string> SlotDimensions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The same context for the foundation, without the slot's dimensions. The foundation is shared by every slot
    /// (ADR005), so what it builds must not depend on which slot a provision started from.
    /// </summary>
    public ResolutionContext ForFoundation() =>
        this with { SlotDimensions = new Dictionary<string, string>(StringComparer.Ordinal) };

    /// <summary>
    /// The execution target this slot runs on. It is null only where there is no environment version to resolve
    /// against.
    /// </summary>
    public TargetIdentity? Target { get; init; }

    /// <summary>
    /// The spec version being resolved for, read as <c>spec.version</c>. Null where nothing placed it.
    /// </summary>
    public string? SpecVersionTag { get; init; }

    /// <summary>The build, for a component. Null for a resource, which has none.</summary>
    public ArtifactIdentity? Artifact { get; init; }

    /// <summary>
    /// What the environment publishes, as JSON by name, read as <c>environment.outputs.&lt;name&gt;</c>. Which
    /// names a blueprint reads is held to its environment contract when it is written (ADR014).
    /// </summary>
    public IReadOnlyDictionary<string, string> EnvironmentOutputs { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>What each named dependency publishes, keyed by the catalogue entry and then by output name.</summary>
    /// <remarks>
    /// A missing entry is the normal early state: a resource not yet provisioned has published nothing. The resolver
    /// reports it as unresolved instead of failing, so a reader can tell "not yet" from "never".
    /// </remarks>
    public IReadOnlyDictionary<EntityRef, IReadOnlyDictionary<string, string>> DependencyOutputs { get; init; } =
        new Dictionary<EntityRef, IReadOnlyDictionary<string, string>>();

    /// <summary>
    /// What the tool step was called with, read as <c>values.*</c> by an output mapping only (ADR012). Null before the
    /// group has resolved its inputs, so no parameter can read it.
    /// </summary>
    public string? ValuesJson { get; init; }

    /// <summary>
    /// The release a chart is installed as, read as <c>release.*</c> by an output mapping only. Null for
    /// work that installs no release.
    /// </summary>
    public ReleaseIdentity? Release { get; init; }

    /// <summary>
    /// Whether this is a resource's teardown whose retention asks for a snapshot first, read as
    /// <c>retention.snapshotBeforeDestroy</c>. False for all other work.
    /// </summary>
    public bool SnapshotBeforeDestroy { get; init; }

    /// <summary>
    /// The instance the work is for, read as <c>instance.marks</c>: the marks the Worker stamps where a provider takes
    /// them for every resource (ADR005). Null where no instance's work is being resolved.
    /// </summary>
    public InstanceMarkIdentity? Mark { get; init; }
}

/// <summary>The instance an instance's marks name: its id, and its type as a mark writes it.</summary>
/// <param name="Type"><c>component</c>, <c>resource</c>, <c>foundation</c> or <c>slot</c>.</param>
public sealed record InstanceMarkIdentity(Guid InstanceId, string Type)
{
    public const string InstanceKey = "lembos-instance";
    public const string TypeKey = "lembos-instance-type";
}

/// <summary>The Helm release a tool step installs: its name, and the namespace it lives in.</summary>
public sealed record ReleaseIdentity(string Name, string Namespace);

/// <param name="IsResource">
/// Which of the two subject roots is readable. A blueprint that names the other root is reported, not resolved to null.
/// </param>
public sealed record SubjectIdentity(
    string Name,
    string Namespace,
    string QualifiedName,
    bool IsResource);

public sealed record EnvironmentIdentity(
    string Name,
    string Namespace,
    string QualifiedName,
    string Type,
    string Stage);

public sealed record TargetIdentity(
    string Name,
    string Provider,
    string Type,
    bool SupportsWorkloadIdentity);

public sealed record ArtifactIdentity(
    string Repository,
    string? Tag,
    string Digest);
