namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Where a <see cref="ValueReference"/> reads from. A closed set, so every reference can be checked for shape when a
/// version is published, not found wrong at deployment.
/// </summary>
/// <remarks>
/// There is deliberately no general expression language and no configuration scope. Both would move errors from
/// publish time to deployment time (see ADR014).
/// </remarks>
public enum ValueReferenceScope
{
    /// <summary>
    /// A named catalogue entry's output: a resource or a component. A spec or environment version writes it. A
    /// blueprint never declares it, because a blueprint cannot know which entry an author means.
    /// </summary>
    Dependency = 1,

    /// <summary>The artifact being deployed: its repository, tag, digest.</summary>
    Artifact = 2,

    /// <summary>
    /// The resolution context, under one <c>context.</c> root: the component, the environment, its slot and the
    /// execution target. All of it is known before any tool step runs, so reading from it costs nothing.
    /// </summary>
    Context = 3,

    /// <summary>
    /// A value the environment publishes as <c>environment.outputs.*</c>. The environment version declares it, or its
    /// substrate's provision produces it. Any blueprint may read it, so no blueprint restates it (see ADR014).
    /// </summary>
    EnvironmentOutputs = 4,

    /// <summary>
    /// <c>outputs.*</c>: what the level that generates a target produced itself. That level is an environment
    /// blueprint's foundation or slot level, or a resource's own deploy. Only a target generation's connection mapping
    /// reads it (ADR005). There, <c>environment.outputs.*</c> is the foundation beside it.
    /// </summary>
    Outputs = 5,

    /// <summary>
    /// <c>values.*</c>: the resolved inputs the tool step was called with, read by a dotted path. Only an output
    /// mapping reads it (ADR012), for a tool with no outputs of its own. What a Helm release exposes depends on the
    /// values and the release name it was installed with.
    /// </summary>
    Values = 6
}
