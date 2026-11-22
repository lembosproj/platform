using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// The property cards of a builder sheet: which cards are open, and which rows of the type's tree sit inside which
/// card. Cards are closed by default. Only one card is open among its siblings. A new card opens on its own.
/// </summary>
/// <remarks>
/// The tree lists its rows depth first: a property, then everything under it, then its next sibling, with each object's
/// add row last. So a card's children are the rows one level deeper, up to the next row that is no deeper than the
/// card. They are found by depth, not by path, because depth still works while a property that was just added has no
/// name yet.
/// </remarks>
public sealed class PropertyCards
{
    private readonly HashSet<Guid> _open = [];

    public bool IsOpen(SchemaPropertyDraft property) => _open.Contains(property.Key);

    /// <summary>Opens a closed card, closing its siblings, or closes an open one.</summary>
    public void Toggle(SchemaTypeDraft owner, SchemaPropertyDraft property)
    {
        if (!_open.Remove(property.Key))
            Open(owner, property);
    }

    /// <summary>Opens a card and closes its siblings, so that only one card of an owner is open at a time.</summary>
    public void Open(SchemaTypeDraft owner, SchemaPropertyDraft property)
    {
        foreach (var sibling in owner.Properties)
            _open.Remove(sibling.Key);

        _open.Add(property.Key);
    }

    /// <summary>
    /// The rows directly inside the card at <paramref name="parent"/>: its properties and the row that adds one. When
    /// <paramref name="parent"/> is -1, these are the sheet's top-level rows.
    /// </summary>
    public static IReadOnlyList<int> ChildrenOf(IReadOnlyList<TypeRow> tree, int parent)
    {
        var depth = parent < 0 ? 0 : tree[parent].Depth;
        var children = new List<int>();

        for (var at = parent + 1; at < tree.Count && (parent < 0 || tree[at].Depth > depth); at++)
        {
            if (tree[at].Depth == depth + 1)
                children.Add(at);
        }

        return children;
    }
}
