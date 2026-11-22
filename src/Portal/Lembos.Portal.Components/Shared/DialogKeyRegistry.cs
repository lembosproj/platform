namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Which dialog keys the components on screen can open. With it, a page can tell a key that nothing opens from a key
/// that a tab inside the page opens.
/// </summary>
/// <remarks>
/// One per circuit. A page and the tabs inside it read the same <c>?dialog=</c>, and each opens only its own dialogs.
/// So no single component knows whether a key it does not declare is stale. Every component declares its keys while
/// it is mounted, and the page clears a key that none of them declares.
/// </remarks>
public sealed class DialogKeyRegistry
{
    private readonly Dictionary<object, string[]> _declared = new(ReferenceEqualityComparer.Instance);

    public void Declare(object owner, IEnumerable<string> keys) => _declared[owner] = [.. keys];

    public void Forget(object owner) => _declared.Remove(owner);

    public bool IsDeclared(string key) =>
        _declared.Values.Any(keys => keys.Contains(key, StringComparer.OrdinalIgnoreCase));
}
