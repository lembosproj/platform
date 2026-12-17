using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;
using Lembos.Orchestrator.GraphQL.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

[ObjectType<SoftwareSystemModel>]
public static partial class SoftwareSystemNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] SoftwareSystemModel system,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(system.OwnerId, cancellationToken);

    /// <summary>The business domain this system is filed under, if it has been placed in one.</summary>
    [FieldPermission(PermissionNames.CatalogDomainsRead)]
    public static async Task<BusinessDomainModel?> GetBusinessDomainAsync(
        [Parent] SoftwareSystemModel system,
        IBusinessDomainByIdDataLoader businessDomainById,
        CancellationToken cancellationToken) =>
        system.BusinessDomainId is { } id
            ? await businessDomainById.LoadAsync(id, cancellationToken)
            : null;

    /// <summary>
    /// The software system's documentation, read from the repository it names; null where no source is set. Whoever may read the
    /// software system may read it.
    /// </summary>
    [FieldPermission(PermissionNames.CatalogSystemsRead)]
    public static async Task<DocumentationModel?> GetDocumentationAsync(
        [Parent] SoftwareSystemModel softwareSystem,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(softwareSystem.Id, cancellationToken);

    /// <summary>
    /// One page of the software system's documentation, rendered as safe HTML with its headings; null where there is no such page.
    /// </summary>
    /// <param name="path">The page's path, as <c>documentation.snapshot.pages</c> lists it. Null opens the first page.</param>
    /// <param name="pageHref">
    /// What a link to another page of the folder points to, a path or a query on the caller's own site, with
    /// <c>{path}</c> where the page's path goes. Null links to the page's path itself.
    /// </param>
    [FieldPermission(PermissionNames.CatalogSystemsRead)]
    public static async Task<DocumentationPageContentModel?> GetDocumentationPageAsync(
        [Parent] SoftwareSystemModel softwareSystem,
        string? path,
        string? pageHref,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        [Service] IDocumentationPages pages,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(softwareSystem.Id, cancellationToken) is { } documentation
            ? await pages.ReadPageAsync(documentation.Id, path, pageHref, cancellationToken)
            : null;
}
