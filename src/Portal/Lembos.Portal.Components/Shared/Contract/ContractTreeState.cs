namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>Which branches of a contract tree a reader has closed, per row of the table.</summary>
/// <remarks>
/// Branches are open by default. The members are what a reader came to see, and closing one is the exception. Each
/// table row is found by its name. The name is unique among one level's inputs or outputs, and a table shows one level.
/// </remarks>
public sealed class ContractTreeState
{
    private readonly Dictionary<string, HashSet<string>> _closed = new(StringComparer.Ordinal);

    public IReadOnlySet<string> ClosedFor(string name) =>
        _closed.TryGetValue(name, out var closed) ? closed : new HashSet<string>(StringComparer.Ordinal);

    public bool IsOpen(string name, ContractRow row) => !ClosedFor(name).Contains(row.Path);

    public void Toggle(string name, ContractRow row)
    {
        if (!_closed.TryGetValue(name, out var closed))
            _closed[name] = closed = new HashSet<string>(StringComparer.Ordinal);

        if (!closed.Remove(row.Path))
            closed.Add(row.Path);
    }
}
