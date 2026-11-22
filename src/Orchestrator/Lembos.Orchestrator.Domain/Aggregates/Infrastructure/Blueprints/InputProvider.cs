namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Which side of the platform supplies a path of a blueprint input: the input itself, or one member of it.
/// </summary>
/// <remarks>
/// A provider, not an owner: it names the side that may answer, not the side that owns what the value means. A path
/// that the blueprint also answers holds a default that this side may change. Only an environment blueprint names
/// <see cref="Environment"/> (see ADR014).
/// </remarks>
public enum InputProvider
{
    /// <summary>The developer's side. It supplies the value in an <c>InstanceSpecVersion</c>.</summary>
    Spec = 1,

    /// <summary>
    /// The platform's side. It supplies the value in an <c>EnvironmentVersion</c>, for values specific to this
    /// blueprint in this environment.
    /// </summary>
    Environment = 2
}
