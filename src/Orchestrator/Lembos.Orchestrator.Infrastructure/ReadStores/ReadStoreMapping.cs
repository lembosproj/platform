using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Infrastructure.ReadStores;

/// <summary>Domain-to-contract mapping for the read side.</summary>
/// <remarks>
/// Single-entity reads map here in memory, because SQL cannot project the converted JSON columns behind
/// <c>AsReadOnly()</c> properties. List reads project scalar columns in SQL and never come through here, which is why
/// the summary DTOs carry no collections.
/// </remarks>
internal static class ReadStoreMapping
{
    /// <summary>What is deployed at an instance, as the read side carries it.</summary>
    /// <param name="canBeReturnedTo">
    /// Whether a rollback may return to it, as its instance says. Never true for the current deployment.
    /// </param>
    public static DeploymentDto? ToDeployment(Deployment? deployment, bool canBeReturnedTo = false) =>
        deployment is null
            ? null
            : new DeploymentDto(
                IdOf(deployment.MadeBy, AutomationEntityTypes.GroupExecution),
                deployment.DeployedAt, deployment.BlueprintVersionRef.Id, deployment.ToolType,
                deployment.ExecutionTargetRef?.Id, deployment.ArtifactRef?.Id, deployment.SpecVersionRef?.Id,
                deployment.EnvironmentVersionRef?.Id, deployment.Ending, deployment.EndedAt,
                IdOf(deployment.EndedBy, AutomationEntityTypes.GroupExecution),
                canBeReturnedTo);

    private static Guid? IdOf(EntityRef? reference, string type) => reference?.Type == type ? reference.Id : null;

    /// <summary>What has been deployed at an instance, newest first.</summary>
    public static IReadOnlyList<DeploymentDto> ToDeployments(Instance instance) =>
        [.. instance.Deployments.Reverse().Select(deployment => ToDeployment(deployment, instance.CanRollBackTo(deployment))!)];

    // Takes a Principal, not a User: an actor may be the platform itself, an integration or an agent, and
    // rendering "who changed this" has to be able to name any of them.
    internal static ActorDto? ToActor(Principal? principal) =>
        principal is null
            ? null
            : new ActorDto(
                principal.Id,
                principal.Name,
                principal is ServiceAccount ? ActorType.ServiceAccount : ActorType.User);

    internal static AuditDto ToAudit<TOwner>(OwnedEntity<Principal, TOwner> entity)
        where TOwner : Entity =>
        new(entity.CreatedAt, ToActor(entity.CreatedBy), entity.LastModifiedAt,
            ToActor(entity.LastModifiedBy), entity.ConcurrencyToken);

    internal static AuditDto ToAudit(AuditableEntity<Principal> entity) =>
        new(entity.CreatedAt, ToActor(entity.CreatedBy), entity.LastModifiedAt,
            ToActor(entity.LastModifiedBy), entity.ConcurrencyToken);

    internal static IReadOnlyList<EntityLinkDto> ToLinks(IEnumerable<EntityLink> links) =>
        [.. links.Select(link => new EntityLinkDto(link.Url, link.Title, link.Icon, link.Type))];

    internal static CatalogMetadataDto ToMetadata(CatalogMetadata metadata) =>
        new(metadata.Description, [.. metadata.Tags], ToLinks(metadata.Links));

    internal static IReadOnlyList<CatalogDependencyDto> ToDependencies(IEnumerable<CatalogDependency> dependencies) =>
        [.. dependencies.Select(dependency => new CatalogDependencyDto(
            dependency.Type.ToString(), dependency.Target.Type, dependency.Target.Id))];

    // ── Governance shapes ──

    internal static Application.Governance.Policies.PolicyScopeDto ToScopeDto(
        Domain.Aggregates.Governance.Policies.PolicyScope scope) =>
        new([.. scope.EntityTypes], [.. scope.SpecificEntities.Select(reference => reference.ToString())]);

    /// <summary>
    /// Clamps paging so a caller cannot ask for an unbounded page. The limit is the contract's own
    /// <see cref="Paging.MaxPageSize"/>, so the API and the store agree on one number.
    /// </summary>
    /// <remarks>
    /// Every page's order must end on something unique: the id, unless a unique name already does. When two rows can
    /// tie, the database may put either first on each read, so a row at a page's edge is shown twice or not at all.
    /// </remarks>
    internal static (int Page, int PageSize, int Skip) Normalize(int page, int pageSize)
    {
        var safePage = page < 1 ? Paging.DefaultPage : page;
        var safeSize = pageSize switch
        {
            < 1 => Paging.DefaultPageSize,
            > Paging.MaxPageSize => Paging.MaxPageSize,
            _ => pageSize
        };
        return (safePage, safeSize, (safePage - 1) * safeSize);
    }
}
