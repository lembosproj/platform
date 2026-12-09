using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Says whether a spec version may be released. It must be one that the subject published, and it must place into no
/// slot that is draining (ADR015).
/// </summary>
internal static class ReleaseVersionCheck
{
    /// <summary>
    /// The spec version a release ships a component with: the one named, which must be published or deprecated, or the
    /// one in force. It is refused where the component has no version in force, because a release would then have no
    /// path to walk it along (ADR015). It is also refused where it places into a slot that is draining.
    /// </summary>
    internal static async ValueTask<EntityRef> SpecVersionAsync(
        IInstanceSpecReader specs,
        IEnvironmentReader environments,
        IEnvironmentInstanceReader environmentInstances,
        Component component,
        Guid? specVersionId,
        CancellationToken ct)
    {
        var spec = await specs.GetBySubjectIdAsync(component.Id, ct);

        var version = specVersionId is { } id
            ? spec?.FindVersion(id)
              ?? throw new OrchestratorDomainException($"That spec version is not one of {component.Name}'s.")
            : spec?.EffectiveVersion
              ?? throw new OrchestratorDomainException(
                  $"{component.Name} has no published spec version, so a release has nothing to walk it with. "
                  + "Publish one first.");

        if (version.Status is not (VersionStatus.Published or VersionStatus.Deprecated))
        {
            throw new OrchestratorDomainException(
                $"Spec version {version.VersionTag} is {version.Status}; a release ships a published one.");
        }

        await RefuseDrainingDestinationsAsync(environments, environmentInstances, component.Name, version, ct);

        return EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id);
    }

    /// <summary>Refuses a release of a version that places into a slot its environment is draining.</summary>
    /// <remarks>
    /// This is where a drain is enforced on the owners of what is deployed in the slot, rather than reported to them.
    /// A draining slot takes no rollout anyway, so a release of such a version would walk its path and skip the slot
    /// and say nothing. Refusing up front, and saying what to do instead, makes the owner publish a version that no
    /// longer names the slot. That is the only way the slot empties, because nothing is torn down for the owners
    /// (ADR005). The spec's readiness applies the same check to the draft before it is published.
    /// </remarks>
    internal static async ValueTask RefuseDrainingDestinationsAsync(
        IEnvironmentReader environments,
        IEnvironmentInstanceReader instances,
        QualifiedName subject,
        InstanceSpecVersion version,
        CancellationToken ct)
    {
        foreach (var entry in version.Intent?.Entries ?? [])
        {
            if ((await environments.GetAsync(entry.EnvironmentRef.Id, ct)) is not { EffectiveVersion: { } inForce } environment)
                continue;

            foreach (var slotName in entry.SlotNames.Select(SlotDefinition.NormaliseName).Where(name => inForce.FindSlot(name) is not null))
            {
                if (await instances.GetForSlotAsync(environment.Id, slotName, ct) is not { State: SlotStatus.Draining } slot)
                    continue;

                throw new OrchestratorDomainException(
                    $"{subject} {version.VersionTag} places into slot '{slot.SlotName}' of {environment.Name}, which is "
                    + $"draining{(slot.DrainingUntil is { } until ? $" until {until:yyyy-MM-dd}" : "")}. Nothing new is "
                    + "released there. Publish a version of the spec that no longer names the slot, then tear down "
                    + "what stands there — the slot's drain plan lists it.");
            }
        }
    }
}
