namespace Lembos.Portal.Components.Shared.Schema;

/// <summary>
/// The kinds offered for a type, in the words of the level's tool, as its kind select and its details list them.
/// </summary>
public static class TypeKinds
{
    /// <summary>
    /// The kinds offered, plus the type's current kind where the offered kinds leave it out. So a save loses nothing
    /// that was read.
    /// </summary>
    public static IEnumerable<(string Type, string Label)> Offered(IReadOnlyList<(string Type, string Label)> kinds, string current) =>
        kinds.Any(kind => kind.Type == current) ? kinds : [.. kinds, .. SchemaTypeDraft.Types.Where(kind => kind.Type == current)];

    /// <summary>A kind's label in the tool's words, else in the general words.</summary>
    public static string? LabelOf(IReadOnlyList<(string Type, string Label)> kinds, string? kind) =>
        kinds.Concat(SchemaTypeDraft.Types).FirstOrDefault(entry => entry.Type == kind).Label ?? kind;
}
