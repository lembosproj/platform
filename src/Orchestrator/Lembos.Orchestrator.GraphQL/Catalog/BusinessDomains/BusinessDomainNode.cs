using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

[ObjectType<BusinessDomainModel>]
public static partial class BusinessDomainNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] BusinessDomainModel domain,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(domain.OwnerId, cancellationToken);

    /// <summary>
    /// The domain this one sits under, if any. A parent is always strictly broader than its child.
    /// </summary>
    /// <remarks>
    /// Self-referential, so a caller walks the hierarchy in one request. The batch makes each level of a tree cost
    /// one query, not one per node.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<BusinessDomainModel?> GetParentAsync(
        [Parent] BusinessDomainModel domain,
        IBusinessDomainByIdDataLoader businessDomainById,
        CancellationToken cancellationToken) =>
        domain.ParentBusinessDomainId is { } id
            ? await businessDomainById.LoadAsync(id, cancellationToken)
            : null;

    /// <summary>
    /// The business domain's documentation, read from the repository it names; null where no source is set. Whoever may read the
    /// business domain may read it.
    /// </summary>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<DocumentationModel?> GetDocumentationAsync(
        [Parent] BusinessDomainModel businessDomain,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(businessDomain.Id, cancellationToken);

    /// <summary>
    /// One page of the business domain's documentation, rendered as safe HTML with its headings; null where there is no such page.
    /// </summary>
    /// <param name="path">The page's path, as <c>documentation.snapshot.pages</c> lists it. Null opens the first page.</param>
    /// <param name="pageHref">
    /// What a link to another page of the folder points to, a path or a query on the caller's own site, with
    /// <c>{path}</c> where the page's path goes. Null links to the page's path itself.
    /// </param>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<DocumentationPageContentModel?> GetDocumentationPageAsync(
        [Parent] BusinessDomainModel businessDomain,
        string? path,
        string? pageHref,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        [Service] IDocumentationPages pages,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(businessDomain.Id, cancellationToken) is { } documentation
            ? await pages.ReadPageAsync(documentation.Id, path, pageHref, cancellationToken)
            : null;
}
