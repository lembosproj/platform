using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <summary>The fields an Api has beyond its own row.</summary>
/// <remarks>
/// Each field resolves only when selected, batched across the page, and states its own permission (see ADR009).
/// </remarks>
[ObjectType<ApiModel>]
public static partial class ApiNode
{
    /// <summary>What declares a dependency on this Api. Its own row does not hold these edges.</summary>
    /// <remarks>
    /// Gated on reading components, because nearly every dependent is a component. A reader who holds this and not
    /// the resource permission sees a resource dependent's name here. They are already reading the Api.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<IReadOnlyList<CatalogDependentDto>> GetDependentsAsync(
        [Parent] ApiModel api,
        IDependentsByTargetIdDataLoader dependentsByTargetId,
        CancellationToken cancellationToken) =>
        await dependentsByTargetId.LoadAsync(api.Id, cancellationToken) ?? [];

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] ApiModel api,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(api.OwnerId, cancellationToken);

    /// <summary>
    /// The software system this Api belongs to. Null until it is attached to one: a shared contract can be catalogued
    /// before anyone owns it.
    /// </summary>
    [FieldPermission(PermissionNames.CatalogSystemsRead)]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemAsync(
        [Parent] ApiModel api,
        ISoftwareSystemByIdDataLoader softwareSystemById,
        CancellationToken cancellationToken) =>
        api.SoftwareSystemId is { } id
            ? await softwareSystemById.LoadAsync(id, cancellationToken)
            : null;

    /// <summary>Every version of this Api's specification, in ordinal order of the version tag.</summary>
    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<IReadOnlyList<ApiSpecVersionDto>> GetSpecVersionsAsync(
        [Parent] ApiModel api,
        ISpecVersionsByApiIdDataLoader specVersionsByApiId,
        CancellationToken cancellationToken) =>
        await specVersionsByApiId.LoadAsync(api.Id, cancellationToken) ?? [];

    /// <summary>One version of this Api's specification, by its version tag. Null when no version has it.</summary>
    /// <remarks>
    /// Its own field so that a caller who wants one spec body does not get every version's body through the list.
    /// Matching is case-insensitive, the same comparison the domain uses to decide a tag is already taken.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<ApiSpecVersionDto?> GetSpecVersionAsync(
        [Parent] ApiModel api,
        string versionTag,
        ISpecVersionsByApiIdDataLoader specVersionsByApiId,
        CancellationToken cancellationToken)
    {
        var versions = await specVersionsByApiId.LoadAsync(api.Id, cancellationToken) ?? [];

        return versions.FirstOrDefault(version =>
            string.Equals(version.VersionTag, versionTag, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The tag of the most recently published spec version that is still preferred. Null when nothing has been
    /// published.
    /// </summary>
    /// <remarks>
    /// Not the highest tag: "1.10" sorts before "1.9" in ordinal order, and a tag says nothing about when it was
    /// published. The aggregate decides which version is latest, and the read model carries its answer.
    /// </remarks>
    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<string?> GetLatestPublishedVersionTagAsync(
        [Parent] ApiModel api,
        ISpecVersionsByApiIdDataLoader specVersionsByApiId,
        CancellationToken cancellationToken)
    {
        var versions = await specVersionsByApiId.LoadAsync(api.Id, cancellationToken) ?? [];

        return versions.FirstOrDefault(version => version.IsLatestPublished)?.VersionTag;
    }

    /// <summary>
    /// The API's documentation, read from the repository it names; null where no source is set. Whoever may read the
    /// API may read it.
    /// </summary>
    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<DocumentationModel?> GetDocumentationAsync(
        [Parent] ApiModel api,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(api.Id, cancellationToken);

    /// <summary>
    /// One page of the API's documentation, rendered as safe HTML with its headings; null where there is no such page.
    /// </summary>
    /// <param name="path">The page's path, as <c>documentation.snapshot.pages</c> lists it. Null opens the first page.</param>
    /// <param name="pageHref">
    /// What a link to another page of the folder points to, a path or a query on the caller's own site, with
    /// <c>{path}</c> where the page's path goes. Null links to the page's path itself.
    /// </param>
    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<DocumentationPageContentModel?> GetDocumentationPageAsync(
        [Parent] ApiModel api,
        string? path,
        string? pageHref,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        [Service] IDocumentationPages pages,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(api.Id, cancellationToken) is { } documentation
            ? await pages.ReadPageAsync(documentation.Id, path, pageHref, cancellationToken)
            : null;
}
