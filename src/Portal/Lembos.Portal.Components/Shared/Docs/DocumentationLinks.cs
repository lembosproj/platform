namespace Lembos.Portal.Components.Shared.Docs;

/// <summary>Addresses into an entity's Docs tab.</summary>
public static class DocumentationLinks
{
    /// <summary>
    /// The entity's Docs tab with <paramref name="path"/> open, at <paramref name="anchor"/> where given; null for a
    /// type of entity the Portal has no page for.
    /// </summary>
    /// <param name="subjectType">The entity's type as the Orchestrator writes it: <c>component</c>, <c>blueprint</c>.</param>
    /// <param name="mark">What a search looked for, which the page then marks; null from anywhere else.</param>
    public static string? PageOf(string subjectType, Guid subjectId, string path, string? anchor = null, string? mark = null)
    {
        if (KindOf(subjectType) is not { } kind)
            return null;

        var fragment = anchor is { Length: > 0 } ? $"#{Uri.EscapeDataString(anchor)}" : string.Empty;
        var marked = mark is { Length: > 0 } ? $"&{DocumentationTab.MarkParam}={Uri.EscapeDataString(mark)}" : string.Empty;
        return $"{kind.HrefFor(subjectId)}?tab={TabKeys.Docs}&{DocumentationTab.PageParam}={Uri.EscapeDataString(path)}{marked}{fragment}";
    }

    /// <summary>The kind an entity's type names, for its icon and its name; null for one the Portal does not know.</summary>
    public static EntityType? KindOf(string subjectType) =>
        EntityTypes.All.FirstOrDefault(kind => kind.TypeName == subjectType);
}
