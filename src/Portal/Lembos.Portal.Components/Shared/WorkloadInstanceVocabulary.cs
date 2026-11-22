using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What kind of building block an instance is running.
/// </summary>
public static class InstanceTypes
{
    public const string Component = "Component";
    public const string Resource = "Resource";

    public static IReadOnlyList<string> All { get; } = [Component, Resource];

    /// <summary>Which catalogue kind a subject id points at, so a row can link to the thing itself.</summary>
    /// <remarks>
    /// The match ignores case, because the read side sends the type in lower case ("resource"). An exact match would
    /// turn every subject into plain text and every resource into a component's glyph, without any error.
    /// </remarks>
    public static EntityType? SubjectType(string? subjectType) =>
        string.Equals(subjectType, Component, StringComparison.OrdinalIgnoreCase) ? EntityTypes.Components
        : string.Equals(subjectType, Resource, StringComparison.OrdinalIgnoreCase) ? EntityTypes.Resources
        : null;
}

/// <summary>
/// Where an instance is in its life.
/// </summary>
/// <remarks>
/// Drift is computed only for <see cref="InstanceLifecycle.Live"/>, because the domain's <c>HasDrifted</c> is gated on
/// it. So the lifecycle is not decoration beside the drift column. It is the reason a Pending row shows no drift. A
/// page that left it out would present "not drifted" as a sign of health for an instance that nothing has touched.
/// </remarks>
public static class InstanceLifecycles
{
    /// <summary>The lifecycles a filter offers: the names an argument takes, in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<InstanceLifecycle>();

    /// <summary>
    /// Whether a rollout into this placement still makes sense.
    /// </summary>
    /// <remarks>
    /// <b><see cref="InstanceLifecycle.Pending"/> counts, and that is the important half.</b> Pending means that intent
    /// is recorded with nothing running yet. That is exactly the state a component is in before its first deployment,
    /// so refusing a rollout there would refuse the rollout that makes it <see cref="InstanceLifecycle.Live"/>.
    /// <para>
    /// <see cref="InstanceLifecycle.Terminating"/> does not count: the instance is being emptied, and installing into
    /// it would undo the drain. Nor does <see cref="InstanceLifecycle.Terminated"/>, which is a record, not a place.
    /// </para>
    /// </remarks>
    public static bool AcceptsRollout(InstanceLifecycle? lifecycle) =>
        lifecycle is InstanceLifecycle.Pending or InstanceLifecycle.Live;

    /// <summary>Whether the instance is being removed or is removed, so a finding about it would be noise.</summary>
    /// <remarks>
    /// This is about whether the instance exists, and says nothing about whether work may be placed there. For a slot,
    /// that is the state its instance keeps (<see cref="SlotStates"/>). Draining is not a lifecycle, so "we are moving
    /// work off eu-west" and "eu-west is being torn down" do not read as one thing.
    /// </remarks>
    public static bool IsGoingAway(InstanceLifecycle lifecycle) =>
        lifecycle is InstanceLifecycle.Terminating or InstanceLifecycle.Terminated;
}

/// <summary>
/// What the execution plane last reported about an instance.
/// </summary>
/// <remarks>
/// Deliberately not part of drift. An unhealthy instance running exactly the right versions has an application
/// problem. Treating it as drift would send a reconciler to redeploy code that is already correct. So the two are
/// shown as separate columns, not folded into one "state".
/// </remarks>
public static class HealthStatuses
{
    /// <summary>
    /// The readings a filter offers, as an argument names them. Unknown means that nothing has reported yet, which is
    /// the honest state before the first health check. It goes last, after the three that a reader is looking for.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        nameof(HealthStatus.Healthy), nameof(HealthStatus.Degraded), nameof(HealthStatus.Unhealthy),
        nameof(HealthStatus.Unknown)
    ];
}

/// <summary>What a workload instance is of, as its type names it.</summary>
/// <param name="Type">The catalogue kind it points at, so a row can link to the thing itself.</param>
public sealed record WorkloadSubject(EntityType Type, Guid Id, string QualifiedName)
{
    public string Href => Type.HrefFor(Id);

    /// <summary>
    /// A component's instance names its component, and a resource's instance names its resource. Each is gated on its
    /// own catalog read. Null where the reader cannot read that catalog. It never returns the other kind instead.
    /// </summary>
    public static WorkloadSubject? Of(object? instance) => instance switch
    {
        IComponentInstanceSubjectFields { Component: { } component } =>
            new WorkloadSubject(EntityTypes.Components, component.Id, component.QualifiedName),
        IResourceInstanceSubjectFields { Resource: { } resource } =>
            new WorkloadSubject(EntityTypes.Resources, resource.Id, resource.QualifiedName),
        _ => null
    };
}
