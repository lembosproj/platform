using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Catalog.Apis;
using Lembos.Orchestrator.GraphQL.Catalog.Components;
using Lembos.Orchestrator.GraphQL.Catalog.Resources;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog;

/// <summary>Resolves what a dependency points at. The dependency itself stores only a type and an id.</summary>
/// <remarks>
/// A field per target type rather than one polymorphic field, because reading each type needs a different
/// permission. Each field returns null when the dependency points at another type, so a caller selects all three.
/// </remarks>
[ObjectType<CatalogDependencyDto>]
public static partial class CatalogDependencyNode
{
    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<ComponentModel?> GetTargetComponentAsync(
        [Parent] CatalogDependencyDto dependency,
        IComponentByIdDataLoader componentById,
        CancellationToken cancellationToken) =>
        IsType(dependency, "component")
            ? await componentById.LoadAsync(dependency.TargetId, cancellationToken)
            : null;

    [FieldPermission(PermissionNames.CatalogApisRead)]
    public static async Task<ApiModel?> GetTargetApiAsync(
        [Parent] CatalogDependencyDto dependency,
        IApiByIdDataLoader apiById,
        CancellationToken cancellationToken) =>
        IsType(dependency, "api")
            ? await apiById.LoadAsync(dependency.TargetId, cancellationToken)
            : null;

    [FieldPermission(PermissionNames.CatalogResourcesRead)]
    public static async Task<ResourceModel?> GetTargetResourceAsync(
        [Parent] CatalogDependencyDto dependency,
        IResourceByIdDataLoader resourceById,
        CancellationToken cancellationToken) =>
        IsType(dependency, "resource")
            ? await resourceById.LoadAsync(dependency.TargetId, cancellationToken)
            : null;

    /// <remarks>
    /// Case-insensitive, because nothing normalises the type string on the <c>EntityRef</c>. A dependency recorded as
    /// "Resource" would otherwise resolve to null and look like a target that no longer exists.
    /// </remarks>
    private static bool IsType(CatalogDependencyDto dependency, string type) =>
        string.Equals(dependency.TargetType, type, StringComparison.OrdinalIgnoreCase);
}
