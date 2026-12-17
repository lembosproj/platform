using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

[ObjectType<BlueprintModel>]
public static partial class BlueprintNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] BlueprintModel blueprint,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(blueprint.OwnerId, cancellationToken);

    /// <summary>Every version of this blueprint, in ordinal order of the version tag.</summary>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<IReadOnlyList<BlueprintVersionDto>> GetVersionsAsync(
        [Parent] BlueprintModel blueprint,
        IVersionsByBlueprintIdDataLoader versionsByBlueprintId,
        CancellationToken cancellationToken) =>
        await versionsByBlueprintId.LoadAsync(blueprint.Id, cancellationToken) ?? [];

    /// <summary>The newest version that can run: published, available, and matching its digest.</summary>
    /// <remarks>
    /// Picked by the flag the read store sets from <c>Blueprint.LatestRunnable</c>, not by comparing tags here
    /// (see ADR009).
    /// </remarks>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<BlueprintVersionDto?> GetLatestRunnableVersionAsync(
        [Parent] BlueprintModel blueprint,
        IVersionsByBlueprintIdDataLoader versionsByBlueprintId,
        CancellationToken cancellationToken)
    {
        var versions = await versionsByBlueprintId.LoadAsync(blueprint.Id, cancellationToken) ?? [];
        return versions.FirstOrDefault(version => version.IsLatestRunnable);
    }

    /// <summary>
    /// The blueprint's documentation, read from the repository it names; null where no source is set. Whoever may read the
    /// blueprint may read it.
    /// </summary>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<DocumentationModel?> GetDocumentationAsync(
        [Parent] BlueprintModel blueprint,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(blueprint.Id, cancellationToken);

    /// <summary>
    /// One page of the blueprint's documentation, rendered as safe HTML with its headings; null where there is no such page.
    /// </summary>
    /// <param name="path">The page's path, as <c>documentation.snapshot.pages</c> lists it. Null opens the first page.</param>
    /// <param name="pageHref">
    /// What a link to another page of the folder points to, a path or a query on the caller's own site, with
    /// <c>{path}</c> where the page's path goes. Null links to the page's path itself.
    /// </param>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static async Task<DocumentationPageContentModel?> GetDocumentationPageAsync(
        [Parent] BlueprintModel blueprint,
        string? path,
        string? pageHref,
        IDocumentationBySubjectIdDataLoader documentationBySubjectId,
        [Service] IDocumentationPages pages,
        CancellationToken cancellationToken) =>
        await documentationBySubjectId.LoadAsync(blueprint.Id, cancellationToken) is { } documentation
            ? await pages.ReadPageAsync(documentation.Id, path, pageHref, cancellationToken)
            : null;
}
