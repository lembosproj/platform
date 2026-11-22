using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery;

/// <summary>
/// What a placement is resolved from: the workload, the subject's identity and each environment. Every query and
/// command that resolves a placement builds them here, in the same way.
/// </summary>
internal static class PlacementContexts
{
    /// <summary>
    /// The workload a placement is resolved for, assembled from the catalogue.
    /// </summary>
    /// <remarks>
    /// The query that reports where a workload may go and the command that places it both use this, on purpose. Two
    /// separate builds of the same context could disagree, for example when one resolves a domain and the other leaves
    /// it null. The Portal would then show an environment as admitted that the command refuses, and nothing in either
    /// would explain it.
    /// <para>
    /// The business domain above the system is looked up here and not in the resolver. A domain service must not use
    /// persistence, so it receives the chain already resolved.
    /// </para>
    /// </remarks>
    internal static async ValueTask<WorkloadContext> BuildWorkloadAsync(
        string subjectType,
        Guid subjectId,
        IComponentReader components,
        IResourceReader resources,
        ISoftwareSystemReader systems,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        var subjectRef = EntityRef.To(subjectType, subjectId);

        var (softwareSystemId, ownerId, blueprintId) = subjectType switch
        {
            CatalogEntityTypes.Component =>
                await components.GetAsync(subjectId, ct) is { } component
                    ? (component.SoftwareSystemId, component.OwnerId, component.BlueprintId)
                    : throw new NotFoundException("Component", subjectId),

            CatalogEntityTypes.Resource =>
                await resources.GetAsync(subjectId, ct) is { } resource
                    ? (resource.SoftwareSystemId, resource.OwnerId, resource.BlueprintId)
                    : throw new NotFoundException("Resource", subjectId),

            _ => throw new OrchestratorDomainException(
                $"'{subjectType}' is not something that can be placed. " +
                "Placement answers for a component or a resource.")
        };

        var system = await systems.GetAsync(softwareSystemId, ct);

        var businessDomainRef = system?.BusinessDomainId is { } domainId
            ? EntityRef.To(CatalogEntityTypes.BusinessDomain, domainId)
            : null;

        var blueprintType = (await blueprints.GetAsync(blueprintId, ct))?.Type
            ?? (subjectType == CatalogEntityTypes.Component
                ? BlueprintType.Component
                : BlueprintType.Resource);

        return new WorkloadContext(
            subjectRef,
            system is null ? null : EntityRef.To(CatalogEntityTypes.SoftwareSystem, system.Id),
            businessDomainRef,
            EntityRef.To(OrganizationEntityTypes.Group, ownerId),
            blueprintType);
    }

    /// <summary>
    /// The subject's own identity, as <c>component.*</c> or <c>resource.*</c> reads it.
    /// </summary>
    internal static async ValueTask<SubjectIdentity> BuildSubjectIdentityAsync(
        string subjectType,
        Guid subjectId,
        IComponentReader components,
        IResourceReader resources,
        CancellationToken ct)
    {
        if (subjectType == CatalogEntityTypes.Resource)
        {
            var resource = await resources.GetAsync(subjectId, ct)
                ?? throw new NotFoundException("Resource", subjectId);

            return new SubjectIdentity(
                resource.Name.Name, resource.Name.Namespace, resource.Name.ToString(), IsResource: true);
        }

        var component = await components.GetAsync(subjectId, ct)
            ?? throw new NotFoundException("Component", subjectId);

        return new SubjectIdentity(
            component.Name.Name, component.Name.Namespace, component.Name.ToString(), IsResource: false);
    }

    /// <summary>
    /// One environment, described the way <c>PlacementResolver</c> filters on it. Null when the environment has
    /// published nothing. An environment that declares no slots offers no slots, so it is treated as not an
    /// environment yet, and not as one that refuses.
    /// </summary>
    internal static async ValueTask<EnvironmentCandidate?> BuildCandidateAsync(
        Domain.Aggregates.Delivery.Environments.Environment environment,
        IEnvironmentInstanceReader environmentInstances,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (environment.EffectiveVersion is not { } version)
            return null;

        var realisations = await environmentInstances.GetForEnvironmentAsync(environment.Id, ct);

        return new EnvironmentCandidate(
            environment.ToRef(),
            environment.Type,
            environment.Stage,
            version.Slots,
            realisations
                .Where(instance => instance.IsStanding)
                .Select(instance => instance.SlotName)
                .ToHashSet(StringComparer.Ordinal),
            DrainingSlots.Of(realisations).In(environment.Id));
    }
}
