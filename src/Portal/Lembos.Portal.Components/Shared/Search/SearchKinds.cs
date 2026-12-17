using Lembos.Components.Icons;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Docs;

namespace Lembos.Portal.Components.Shared.Search;

/// <summary>An entity whose documentation alone the search looks through, as its Docs tab opens it.</summary>
/// <param name="Noun">What the entity is, as its pages say it: <c>business domain</c>, <c>blueprint</c>.</param>
public sealed record SearchScope(Guid SubjectId, string Noun);

/// <summary>One thing the bar's search found: what it is called, a line about it, and where it opens.</summary>
/// <param name="Match">Set for a documentation match, which is drawn with its line and its entities.</param>
public sealed record SearchHit(string Key, string Title, string? Detail, string? Href, IDocumentationMatchFields? Match = null);

/// <summary>What the bar's search found of one kind: as many as there are, and the first few.</summary>
public sealed record SearchGroup(SearchKind Kind, int Total, IReadOnlyList<SearchHit> Hits);

/// <summary>
/// A kind of thing the bar's search looks through, shown as a heading over what it found and as a chip that narrows
/// the search to it.
/// </summary>
/// <param name="Key">The kind's flag in the search operation, which asks for it only when the reader may read it.</param>
/// <param name="Kind">The entity kind, for its list page; null for documentation, which has none.</param>
public sealed record SearchKind(
    string Key,
    string Label,
    string Icon,
    string Permission,
    EntityType? Kind,
    Func<ISearchPortalResult, string, Guid?, SearchGroupData?> Read)
{
    /// <summary>The kind's list page, searched for the same words; null for documentation.</summary>
    public string? SeeAllHref(string text) => Kind is { } kind ? $"{kind.Href}?q={Uri.EscapeDataString(text)}" : null;
}

/// <summary>What one kind's part of the search answer holds.</summary>
public sealed record SearchGroupData(int Total, IReadOnlyList<SearchHit> Hits);

/// <summary>The kinds the bar's search looks through, in the order their groups are shown.</summary>
/// <remarks>
/// Documentation first: words typed into a search are more often a question than a name. Then the kinds in the rail's
/// order, the catalog's before the platform's and the organisation's.
/// </remarks>
public static class SearchKinds
{
    public static readonly IReadOnlyList<SearchKind> All =
    [
        new("documentation", "Documentation", LembosIcons.Documentation, PermissionNames.CatalogComponentsRead, null,
            (result, text, scope) => result.SearchDocumentation is { } found
                ? new(found.TotalCount, [.. found.Nodes?.Select(match => new SearchHit(
                    $"documentation:{match.Id}", match.PageTitle, match.Heading,
                    (match.Subjects.FirstOrDefault(subject => subject.Id == scope) ?? match.Subjects.FirstOrDefault()) is { } subject
                        ? DocumentationLinks.PageOf(subject.Type, subject.Id, subject.Path, match.Anchor, text)
                        : null,
                    match)) ?? []])
                : null),
        Entity("businessDomains", EntityTypes.BusinessDomains, result => result.BusinessDomains is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.BusinessDomains, node.Id, node.Name, null)) ?? []])
            : null),
        Entity("softwareSystems", EntityTypes.SoftwareSystems, result => result.SoftwareSystems is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.SoftwareSystems, node.Id, node.Name, null)) ?? []])
            : null),
        Entity("components", EntityTypes.Components, result => result.Components is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Components, node.Id, node.Name, null)) ?? []])
            : null),
        Entity("apis", EntityTypes.Apis, result => result.Apis is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Apis, node.Id, node.Name, null)) ?? []])
            : null),
        Entity("resources", EntityTypes.Resources, result => result.Resources is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Resources, node.Id, node.Name, null)) ?? []])
            : null),
        Entity("blueprints", EntityTypes.Blueprints, result => result.Blueprints is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Blueprints, node.Id, node.Name, node.Description)) ?? []])
            : null),
        Entity("environments", EntityTypes.Environments, result => result.Environments is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Environments, node.Id, node.Name, node.Description)) ?? []])
            : null),
        Entity("executionTargets", EntityTypes.ExecutionTargets, result => result.ExecutionTargets is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.ExecutionTargets, node.Id, node.QualifiedName, node.Description)) ?? []])
            : null),
        Entity("policies", EntityTypes.Policies, result => result.Policies is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Policies, node.Id, node.Name, node.Description)) ?? []])
            : null),
        Entity("groups", EntityTypes.Groups, result => result.Groups is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Groups, node.Id, node.Name, node.Description)) ?? []])
            : null),
        Entity("users", EntityTypes.Users, result => result.Users is { } found
            ? new(found.TotalCount, [.. found.Nodes?.Select(node => Hit(EntityTypes.Users, node.Id, node.Name, node.Email)) ?? []])
            : null)
    ];

    private static SearchKind Entity(string key, EntityType kind, Func<ISearchPortalResult, SearchGroupData?> read) =>
        new(key, kind.Label, kind.Icon, kind.ReadPermission, kind, (result, _, _) => read(result));

    private static SearchHit Hit(EntityType kind, Guid id, string name, string? detail) =>
        new($"{kind.Slug}:{id}", name, detail, kind.HrefFor(id));
}
