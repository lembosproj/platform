using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>What placing one slot did.</summary>
internal enum PlacementChange
{
    Created,
    Repointed,
    Unchanged,

    /// <summary>The slot takes nothing now — gone, draining, or held — and nothing was placed.</summary>
    Skipped
}

/// <param name="Incomplete">References that could not be read here yet, and why a slot was skipped.</param>
internal sealed record PlacementOutcome(
    PlacementChange Change,
    WorkloadInstance? Instance,
    IReadOnlyList<string> Incomplete);

/// <summary>
/// Makes a subject's placement in one slot say what its version in force asks for there (ADR015).
/// </summary>
/// <remarks>
/// <b>Where placements come from.</b> A rollout into a slot asks for its placement through
/// <see cref="EnsureForRolloutAsync"/>. It creates the placement when there is none, and repoints it to the version in
/// force when there is one. So a placement exists wherever something has been deployed, and a new version takes effect
/// at the next rollout into each place.
/// <para>
/// Its callers construct it over the repositories they already hold, because it coordinates several aggregates and
/// owns none.
/// </para>
/// </remarks>
internal sealed class DeliveryPlacementResolver(
    IInstanceSpecRepository specs,
    IComponentRepository components,
    IResourceRepository resources,
    ISoftwareSystemRepository systems,
    IBlueprintRepository blueprints,
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository environmentInstances,
    IPlacementRuleRepository rules,
    IWorkloadInstanceRepository workloadInstances,
    IExecutionTargetRepository executionTargets,
    IArtifactRepository artifacts)
{
    /// <summary>
    /// The component's placement in one slot. It is created, or brought up to the version in force or to the named
    /// version that a release pins (ADR015). It is refused, with the plan's own reason, when the version does not want
    /// it here or a rule does not allow it.
    /// </summary>
    /// <remarks>
    /// A component whose spec declares no intent keeps the placements it already has. Nothing says where it wants to
    /// run, so nothing can say that a placement is wrong. It is refused only when there is no placement to keep.
    /// </remarks>
    public async ValueTask<PlacementOutcome> EnsureForRolloutAsync(
        Guid componentId,
        Guid environmentId,
        string slotName,
        Guid actorId,
        CancellationToken cancellationToken,
        Guid? specVersionId = null)
    {
        var subjectRef = EntityRef.To(CatalogEntityTypes.Component, componentId);
        var existing = await workloadInstances.GetByKeyAsync(subjectRef, environmentId, slotName, cancellationToken);

        var spec = await specs.GetBySubjectIdAsync(componentId, cancellationToken);
        var chosen = specVersionId is { } id ? spec?.FindVersion(id) : spec?.EffectiveVersion;

        if (chosen is not { Intent: not null } version)
        {
            return existing is not null
                ? new PlacementOutcome(PlacementChange.Unchanged, existing, [])
                : throw new OrchestratorDomainException(
                    "This component has no published version saying where it runs, so nothing can be placed for it. "
                    + "Publish a version whose delivery names this slot.");
        }

        var plan = await DeliveryPlanResolver.BuildAsync(
            componentId, CatalogEntityTypes.Component, specs, components, resources, systems, blueprints,
            environments, environmentInstances, rules, workloadInstances, cancellationToken, version.Id);

        var planned = plan.Wanted.FirstOrDefault(candidate =>
            candidate.EnvironmentId == environmentId
            && string.Equals(candidate.SlotName, slotName, StringComparison.Ordinal));

        if (planned is null)
            throw new OrchestratorDomainException(WhyNotHere(plan, version.VersionTag, environmentId, slotName));

        var subject = await PlacementContexts.BuildSubjectIdentityAsync(
            CatalogEntityTypes.Component, componentId, components, resources, cancellationToken);

        var outcome = await PlaceAsync(spec!, version, CatalogEntityTypes.Component, componentId, subject, planned, actorId,
            cancellationToken);

        return outcome.Instance is not null
            ? outcome
            : throw new OrchestratorDomainException(
                outcome.Incomplete.FirstOrDefault() ?? $"Slot '{slotName}' takes no new work now, so nothing is placed there.");
    }

    /// <summary>Why the plan does not want this slot, in its own words.</summary>
    private static string WhyNotHere(DeliveryPlanDto plan, string versionTag, Guid environmentId, string slotName) =>
        plan.Refused.FirstOrDefault(refused => refused.EnvironmentId == environmentId) is { } refused
            ? refused.GoverningRuleName is { Length: > 0 } rule
                ? $"Rule '{rule}' does not allow this component in {refused.EnvironmentName}."
                : $"No placement rule admits this component in {refused.EnvironmentName}."
            : plan.Unresolvable.FirstOrDefault(entry => entry.EnvironmentId == environmentId
                                                        && string.Equals(entry.SlotName, slotName, StringComparison.Ordinal)) is { } unresolvable
                ? $"{unresolvable.EnvironmentName}/{slotName}: {unresolvable.Reason}"
                : plan.Draining.FirstOrDefault(entry => entry.EnvironmentId == environmentId
                                                        && string.Equals(entry.SlotName, slotName, StringComparison.Ordinal)) is { } draining
                    ? $"Slot '{slotName}' of {draining.EnvironmentName} is draining, so nothing new is placed there."
                    : $"Version '{versionTag}' does not ask to run in slot '{slotName}' here. Where it runs is the "
                      + "version's delivery to say.";

    /// <summary>
    /// Places one slot that a plan wants: creates the placement, repoints it, or leaves it unchanged.
    /// </summary>
    public async ValueTask<PlacementOutcome> PlaceAsync(
        InstanceSpec spec,
        InstanceSpecVersion version,
        string subjectType,
        Guid subjectId,
        SubjectIdentity subject,
        PlannedInstanceDto planned,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var subjectRef = EntityRef.To(subjectType, subjectId);
        var type = subjectType == CatalogEntityTypes.Component
            ? InstanceType.Component
            : InstanceType.Resource;

        var destination = await environmentInstances.GetForSlotAsync(
            planned.EnvironmentId, planned.SlotName, cancellationToken);

        // Present: the plan was resolved against this environment moments ago.
        var environment = (await environments.GetAsync(planned.EnvironmentId, cancellationToken))!;

        // A realisation that has gone away between planning and applying, or a slot that has started
        // draining since. Skipped rather than refused: the rest of the plan is still correct, and the
        // next apply will pick it up — or report the slot as draining.
        if (destination is null || !SlotAdmission.TakesRollouts(environment, destination))
            return new PlacementOutcome(PlacementChange.Skipped, null, []);

        var environmentVersionRef = environment.EffectiveVersion is { } effective
            ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, effective.Id)
            : null;

        var existing = await workloadInstances.GetByKeyAsync(
            subjectRef, planned.EnvironmentId, planned.SlotName, cancellationToken);

        // One being torn down finishes going first; the next rollout places it again.
        if (existing is { Lifecycle: InstanceLifecycle.Terminating })
        {
            return new PlacementOutcome(
                PlacementChange.Skipped,
                null,
                [$"{environment.Name}/{planned.SlotName}: it is being torn down, so it is placed again once that has finished."]);
        }

        // One torn down is placed again, as the spec version still asks (the same record, so its history reads as one).
        var tornDown = existing is { Lifecycle: InstanceLifecycle.Terminated };

        // A cordoned or draining slot takes nothing new, a placement torn down there included. Reported, because the
        // version asks for an instance here and the author should see why it has none.
        if ((existing is null || tornDown) && !SlotAdmission.AcceptsNewWork(environment, destination))
        {
            return new PlacementOutcome(
                PlacementChange.Skipped,
                null,
                [$"{environment.Name}/{planned.SlotName}: {SlotAdmission.WhyNotSchedulable(environment, destination)}, "
                 + "so no new instance is placed there."]);
        }

        // The values this version comes to *here*, which is the half a spec version deliberately
        // cannot state. An unreadable reference leaves its parameter out and is reported rather
        // than thrown on: a dependency that has not been provisioned yet has published nothing,
        // and a workload reading it is waiting rather than wrong.
        var resolution = InputResolver.Resolve(
            version.ValuesFor(EntityRef.To(DeliveryEntityTypes.Environment, planned.EnvironmentId), planned.SlotName),
            await BuildContextAsync(
                subjectRef, subject, environment, destination, version, existing, cancellationToken));

        IReadOnlyList<string> incomplete = resolution.IsComplete
            ? []
            : [.. resolution.Unresolved.Select(reference => $"{environment.Name}/{planned.SlotName}: {reference}")];

        if (existing is null || tornDown)
        {
            // A new placement runs the blueprint version the spec version names — the spec pins the blueprint, the
            // blueprint the chart. No build: a placement says what should run here, and which build does is a
            // release's decision, recorded on the placement when a rollout into it is asked for.
            var chartId = planned.BlueprintVersionId;

            var asked = new DesiredState(
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, chartId),
                null,
                EntityRef.To(InstanceSpecVersion.SpecVersionRefType, version.Id),
                environmentVersionRef,
                resolution.Json);

            if (existing is not null)
            {
                existing.Reinstate(asked, actorId);
                workloadInstances.Update(existing);
                return new PlacementOutcome(PlacementChange.Created, existing, incomplete);
            }

            var placed = WorkloadInstance.For(
                type,
                subjectRef,
                EntityRef.To(DeliveryEntityTypes.Environment, planned.EnvironmentId),
                destination.Id,
                destination.SlotName,
                asked,
                spec.OwnerId,
                actorId);

            workloadInstances.Add(placed);
            return new PlacementOutcome(PlacementChange.Created, placed, incomplete);
        }

        // The pins this version decides, over what the instance already holds. The artifact is
        // deliberately untouched: a spec publish is not a rollout, and clearing a running build to
        // match a declaration that never named one would stop the workload.
        var desired = existing.Desired;

        var updated = new DesiredState(
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, planned.BlueprintVersionId),
            desired.ArtifactRef,
            EntityRef.To(InstanceSpecVersion.SpecVersionRefType, version.Id),
            environmentVersionRef ?? desired.EnvironmentVersionRef,
            // What could not be read is kept from the last resolution rather than wiped. A
            // half-resolved render replacing a complete one would take values away from a running
            // workload because a dependency was briefly unreachable.
            resolution.IsComplete ? resolution.Json : desired.InputsJson);

        // Not `updated == desired`. That comparison is the *drift* one, and it deliberately
        // excludes the spec and environment version refs — two states pinning identical versions
        // are not in drift just because the reasoning behind them was recorded differently. Using
        // it here would mean provenance was never written at all: the one field this apply exists
        // to set is the one the equality ignores.
        var unchangedPins = updated == desired;
        var unchangedProvenance =
            updated.InstanceSpecVersionRef == desired.InstanceSpecVersionRef
            && updated.EnvironmentVersionRef == desired.EnvironmentVersionRef;

        if (unchangedPins && unchangedProvenance)
            return new PlacementOutcome(PlacementChange.Unchanged, existing, incomplete);

        existing.SetDesiredState(updated, actorId);
        workloadInstances.Update(existing);
        return new PlacementOutcome(PlacementChange.Repointed, existing, incomplete);
    }

    /// <summary>
    /// The facts this instance's values may read, gathered for one destination.
    /// </summary>
    /// <remarks>
    /// What its dependencies publish is read here, where the spec's values resolve, by the interim binding rule
    /// (<see cref="DependencyOutputReader"/>). The rule reads the dependency in this slot, or else in the one slot it
    /// is placed in. A dependency that is not built yet has published nothing, so its reference comes back unresolved
    /// and the placement reports it.
    /// </remarks>
    private async ValueTask<ResolutionContext> BuildContextAsync(
        EntityRef subjectRef,
        SubjectIdentity subject,
        Domain.Aggregates.Delivery.Environments.Environment environment,
        SlotInstance destination,
        InstanceSpecVersion version,
        WorkloadInstance? existing,
        CancellationToken ct)
    {
        // Where a deploy would go, so target.* materialises here as it will there.
        var target = await blueprints.GetVersionByIdAsync(version.BlueprintVersionRef.Id, ct) is { } blueprint
            ? await InstanceTargetResolver.FindAsync(
                environment, environment.EffectiveVersion, destination.SlotName, destination, blueprint.Tool,
                executionTargets, blueprints, ct)
            : null;

        // The build the instance is already running. A spec publish is not a rollout, so the artifact
        // a value reads is whatever is installed, not one this apply chose.
        var artifact = existing?.Desired.ArtifactRef is { } artifactRef
            ? await artifacts.GetAsync(artifactRef.Id, ct)
            : null;

        // The same builder a deploy uses, so a spec resolves here as it will when it runs. Configuration is
        // deliberately absent: what the configuration provides is a deploy's, resolved when the deploy knows which
        // layers are in force, and a placement answering it would be a second, earlier answer.
        var environmentBlueprintVersion = environment.EffectiveVersion is { } effective
            ? await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(effective.BlueprintVersionRef.Id, ct)
            : null;

        return ResolutionContexts.For(
            subject,
            environment,
            environment.EffectiveVersion,
            destination.SlotName,
            destination,
            target,
            artifact,
            version.VersionTag,
            environmentBlueprintVersion,
            await DependencyOutputReader.ForAsync(
                subjectRef, environment.Id, destination.SlotName, components, resources, workloadInstances, ct));
    }
}
