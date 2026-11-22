using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// The repositories a workflow's subject can live in, injected together because reach needs all three.
/// </summary>
internal sealed record SubjectRepositories(
    IComponentRepository Components,
    IResourceRepository Resources,
    IEnvironmentInstanceRepository Instances);

/// <summary>Reach over what a workflow works on, checked when a person takes an action on it (ADR006).</summary>
/// <remarks>
/// A workflow has no owner of its own, because it is the record of an action. So reach is checked against what it works
/// on: the component or the resource, or the slot or foundation that an environment's level builds. It is checked when
/// a person decides something — approving, rejecting, cancelling, retrying. It is not checked on the steps that the
/// execution plane moves after that, because that would stop work halfway for reasons that have nothing to do with it.
/// </remarks>
internal static class SubjectReachCheck
{
    internal static async ValueTask<Component> EnsureReachesComponentAsync(
        IComponentReader components,
        IOwnershipGuard ownership,
        Guid componentId,
        CancellationToken ct)
    {
        var component = await components.GetAsync(componentId, ct)
            ?? throw new NotFoundException("Component", componentId);

        await ownership.EnsureReachesAsync(component.OwnerId, component.Name.ToString(), ct);
        return component;
    }

    internal static async ValueTask<Resource> EnsureReachesResourceAsync(
        IResourceReader resources,
        IOwnershipGuard ownership,
        Guid resourceId,
        CancellationToken ct)
    {
        var resource = await resources.GetAsync(resourceId, ct)
            ?? throw new NotFoundException("Resource", resourceId);

        await ownership.EnsureReachesAsync(resource.OwnerId, resource.Name.ToString(), ct);
        return resource;
    }

    /// <summary>
    /// Reach over the slot one of an environment's levels builds, checked against the slot instance's own owner.
    /// </summary>
    /// <remarks>
    /// The instance rather than the environment above it, because the instance is what carries an owner for this
    /// purpose. A slot realised for one team in a shared environment is approved by that team.
    /// </remarks>
    internal static async ValueTask EnsureReachesSlotAsync(
        IEnvironmentInstanceReader instances,
        IOwnershipGuard ownership,
        Guid instanceId,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(instanceId, ct)
            ?? throw new NotFoundException("EnvironmentInstance", instanceId);

        await ownership.EnsureReachesAsync(
            instance.OwnerId, instance.EnvironmentRef, name => $"{name}/{instance.SlotName}", ct);
    }

    /// <summary>Reach over an environment's foundation, which is under every slot of it.</summary>
    internal static async ValueTask EnsureReachesFoundationAsync(
        IEnvironmentInstanceReader instances,
        IOwnershipGuard ownership,
        Guid environmentId,
        CancellationToken ct)
    {
        var foundation = await instances.GetFoundationAsync(environmentId, ct)
            ?? throw new NotFoundException("FoundationInstance", environmentId);

        await ownership.EnsureReachesAsync(
            foundation.OwnerId, foundation.EnvironmentRef, name => $"the foundation of {name}", ct);
    }
}
